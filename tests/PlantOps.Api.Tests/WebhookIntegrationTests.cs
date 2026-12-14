using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Integration"), NonParallelizable]
public sealed class WebhookIntegrationTests
{
    private HttpClient _api = null!;
    private readonly HttpClient _receiver = new() { BaseAddress = new Uri("http://127.0.0.1:5085") };
    private string _connection = null!;
    private Guid _machineId;
    private string _code = null!;

    [OneTimeSetUp]
    public async Task Configure()
    {
        var url = Environment.GetEnvironmentVariable("PLANTOPS_TEST_BASE_URL");
        var accountsFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS");
        if (url is null || accountsFile is null) Assert.Ignore("Use scripts/test-authentication.ps1 to supply a local receiver and API.");
        var uri = new Uri(url!); Assert.That(uri.IsLoopback, Is.True);
        using var settings = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("PLANTOPS_TEST_SETTINGS")!));
        _connection = settings.RootElement.GetProperty("ConnectionStrings").GetProperty("PlantOps").GetString()!;
        _api = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = uri };
        var account = JsonSerializer.Deserialize<Account[]>(File.ReadAllText(accountsFile!), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!.Single(account => account.Role == "Supervisor");
        using var login = await Post("/api/auth/login", new { account.Email, account.Password });
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
    private PlantOpsDbContext Database() => new(new DbContextOptionsBuilder<PlantOpsDbContext>().UseSqlServer(_connection).Options);
    private async Task<HttpResponseMessage> Post(string path, object body)
    {
        var token = await _api.GetFromJsonAsync<TokenResponse>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token!.Token);
        return await _api.SendAsync(request);
    }
    private async Task<Guid> Trigger(string prefix)
    {
        _code = prefix + Guid.NewGuid().ToString("N")[..10];
        var machine = new Machine { Code = _code, Name = "Temporary webhook integration machine", Location = "Integration tests", IsSimulated = true, SimulationScenario = SimulationScenario.None,
            MinTemperatureC = 20, MaxTemperatureC = 80, MinPressureBar = 0, MaxPressureBar = 5, MinSpeedRpm = 200, MaxSpeedRpm = 1800 };
        _machineId = machine.Id;
        await using (var database = Database()) { database.Machines.Add(machine); await database.SaveChangesAsync(); }
        using var response = await Post($"/api/simulation/machines/{_machineId}/scenario", new { Scenario = "HighTemperature" });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var alerts = await _api.GetFromJsonAsync<AlertList>($"/api/alerts?machineId={_machineId}");
        return alerts!.Items.Single().Id;
    }
    private async Task<AlertDetail> WaitFor(Guid alertId, string expected)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(25))
        {
            var detail = await _api.GetFromJsonAsync<AlertDetail>($"/api/alerts/{alertId}");
            if (detail!.Notification.Status == expected) return detail;
            await Task.Delay(200);
        }
        Assert.Fail("Notification did not reach expected delivery state: " + expected);
        return null!;
    }
    private async Task<Captured[]> ReadCaptured() => (await _receiver.GetFromJsonAsync<Captured[]>($"/events?code={_code}"))!;

    [TearDown]
    public async Task Cleanup()
    {
        if (_machineId == Guid.Empty) return;
        await using var database = Database();
        await TestDataCleanup.RemoveMachineAsync(database, _machineId);
        _machineId = Guid.Empty;
    }
    [OneTimeTearDown]
    public void DisposeClients() { _api?.Dispose(); _receiver.Dispose(); }

    [Test]
    public async Task NewAlertIsDeliveredOnceDespiteRepeatedBreaches()
    {
        var id = await Trigger("HOOK-SUCCESS-");
        var detail = await WaitFor(id, "Sent");
        Assert.That(detail.Notification.Attempts, Is.EqualTo(1));
        var events = await ReadCaptured();
        Assert.That(events, Has.Length.EqualTo(1));
        Assert.That(events[0].EventType, Is.EqualTo("plantops.alert.raised"));
        Assert.That(events[0].IdempotencyKey, Is.EqualTo(events[0].EventId.ToString()));
        using var payload = JsonDocument.Parse(events[0].Body);
        Assert.That(payload.RootElement.GetProperty("alert").GetProperty("id").GetGuid(), Is.EqualTo(id));
        Assert.That(events[0].Body.ToLowerInvariant(), Does.Not.Contain("password").And.Not.Contain("operator@"));
        using var generate = await Post("/api/simulation/generate", new { });
        Assert.That(generate.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await Task.Delay(1200);
        Assert.That(await ReadCaptured(), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task TransientFailureRetriesWithSamePayloadAndEventId()
    {
        var id = await Trigger("HOOK-RETRY-");
        var detail = await WaitFor(id, "Sent");
        Assert.That(detail.Notification.Attempts, Is.EqualTo(2));
        var events = await ReadCaptured();
        Assert.That(events, Has.Length.EqualTo(2));
        Assert.That(events.Select(item => item.IdempotencyKey).Distinct().Count(), Is.EqualTo(1));
        Assert.That(events.Select(item => item.Body).Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task PermanentFailureDoesNotDeleteTheAlertOrRetryForever()
    {
        var id = await Trigger("HOOK-PERM-");
        var detail = await WaitFor(id, "Failed");
        Assert.That(detail.Alert.Status, Is.EqualTo("Active"));
        Assert.That(detail.Notification.Attempts, Is.EqualTo(1));
        Assert.That(detail.Notification.LastError, Does.Contain("400"));
        Assert.That(await ReadCaptured(), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task TemporaryFailuresStopAfterConfiguredAttemptLimit()
    {
        var id = await Trigger("HOOK-EXHAUST-");
        var detail = await WaitFor(id, "Failed");
        Assert.That(detail.Notification.Attempts, Is.EqualTo(3));
        Assert.That(await ReadCaptured(), Has.Length.EqualTo(3));
        await Task.Delay(1200);
        Assert.That(await ReadCaptured(), Has.Length.EqualTo(3));
    }

    [Test]
    public async Task ExpiredLeaseCanBeRecoveredWithoutChangingEventIdentity()
    {
        var id = await Trigger("HOOK-LEASE-");
        await WaitFor(id, "Sent");
        await using (var database = Database())
        {
            await database.AlertNotifications.Where(item => item.AlertId == id).ExecuteUpdateAsync(set => set
                .SetProperty(item => item.State, NotificationState.Sending)
                .SetProperty(item => item.AttemptCount, 1)
                .SetProperty(item => item.LeaseId, Guid.NewGuid())
                .SetProperty(item => item.LeaseUntilUtc, DateTimeOffset.UtcNow.AddSeconds(-1)));
        }
        var recovered = await WaitFor(id, "Sent");
        Assert.That(recovered.Notification.Attempts, Is.EqualTo(2));
        Assert.That((await ReadCaptured()).Select(item => item.IdempotencyKey).Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task DeliveryStatusDoesNotExposeReceiverUrlOrPayload()
    {
        var id = await Trigger("HOOK-SUCCESS-");
        await WaitFor(id, "Sent");
        using var response = await _api.GetAsync($"/api/alerts/{id}");
        var json = await response.Content.ReadAsStringAsync();
        Assert.That(json, Does.Not.Contain("127.0.0.1:5085").And.Not.Contain("endpoint").And.Not.Contain("payloadJson"));
    }

    private sealed record Account(string Email, string Password, string Role);
    private sealed record TokenResponse(string Token);
    private sealed record AlertView(Guid Id, string Status);
    private sealed record AlertList(AlertView[] Items);
    private sealed record NotificationView(string Status, int Attempts, string? LastError);
    private sealed record AlertDetail(AlertView Alert, NotificationView Notification);
    private sealed record Captured(Guid EventId, string EventType, string IdempotencyKey, string Body);
}
