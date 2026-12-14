using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Controllers;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Integration"), NonParallelizable]
public sealed class AlertIntegrationTests
{
    private HttpClient _operator = null!;
    private HttpClient _supervisor = null!;
    private Uri _baseUri = null!;
    private string _connection = null!;
    private Guid _machineId;
    private string _operatorId = null!;

    [OneTimeSetUp]
    public async Task Configure()
    {
        var url = Environment.GetEnvironmentVariable("PLANTOPS_TEST_BASE_URL");
        var accountsFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS");
        if (url is null || accountsFile is null) Assert.Ignore("Use scripts/test-authentication.ps1 for real API/SQL tests.");
        _baseUri = new Uri(url!);
        Assert.That(_baseUri.IsLoopback, Is.True);
        using var settings = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("PLANTOPS_TEST_SETTINGS")!));
        _connection = settings.RootElement.GetProperty("ConnectionStrings").GetProperty("PlantOps").GetString()!;
        var accounts = JsonSerializer.Deserialize<Account[]>(File.ReadAllText(accountsFile!), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        _operator = await Login(accounts.Single(account => account.Role == "Operator"));
        _supervisor = await Login(accounts.Single(account => account.Role == "Supervisor"));
        _operatorId = (await _operator.GetFromJsonAsync<UserSession>("/api/auth/me"))!.Id;
        await using var cleanupDatabase = Database();
        await TestDataCleanup.RemoveAbandonedMachinesAsync(cleanupDatabase);
    }

    private PlantOpsDbContext Database() => new(new DbContextOptionsBuilder<PlantOpsDbContext>().UseSqlServer(_connection).Options);
    private async Task<HttpClient> Login(Account account)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = _baseUri };
        using var response = await Post(client, "/api/auth/login", new { account.Email, account.Password });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return client;
    }
    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object body)
    {
        var token = await client.GetFromJsonAsync<TokenResponse>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", token!.Token);
        return await client.SendAsync(request);
    }
    private async Task<AlertView> Trigger()
    {
        using var response = await Post(_supervisor, $"/api/simulation/machines/{_machineId}/scenario", new { Scenario = "HighTemperature" });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var list = await List();
        Assert.That(list.Items, Has.Length.EqualTo(1));
        return list.Items[0];
    }
    private async Task<AlertList> List() => (await _operator.GetFromJsonAsync<AlertList>($"/api/alerts?machineId={_machineId}&status=Open"))!;
    private async Task<AlertDetail> Detail(Guid id) => (await _operator.GetFromJsonAsync<AlertDetail>($"/api/alerts/{id}"))!;

    [SetUp]
    public async Task CreateIsolatedMachine()
    {
        await using var database = Database();
        var machine = new Machine
        {
            Code = "ALERT-TEST-" + Guid.NewGuid().ToString("N")[..10], Name = "Temporary alert integration machine",
            Location = "Integration tests", IsSimulated = true, SimulationScenario = SimulationScenario.None,
            MinTemperatureC = 20, MaxTemperatureC = 80, MinPressureBar = 0, MaxPressureBar = 5,
            MinSpeedRpm = 200, MaxSpeedRpm = 1800
        };
        _machineId = machine.Id;
        database.Machines.Add(machine);
        await database.SaveChangesAsync();
    }

    [TearDown]
    public async Task RemoveIsolatedMachine()
    {
        await using var database = Database();
        await TestDataCleanup.RemoveMachineAsync(database, _machineId);
    }

    [OneTimeTearDown]
    public void DisposeClients() { _operator?.Dispose(); _supervisor?.Dispose(); }

    [Test]
    public async Task AnonymousCannotReadOrAcknowledgeAlerts()
    {
        using var client = new HttpClient { BaseAddress = _baseUri };
        using var list = await client.GetAsync("/api/alerts");
        using var acknowledge = await client.PostAsJsonAsync($"/api/alerts/{Guid.NewGuid()}/acknowledge", new { RowVersion = Convert.ToBase64String(new byte[8]) });
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(acknowledge.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task RepeatedBreachesKeepOneAlertAndItsOriginalReading()
    {
        var alert = await Trigger();
        var initial = await Detail(alert.Id);
        for (var tick = 0; tick < 3; tick++)
        {
            using var response = await Post(_supervisor, "/api/simulation/generate", new { });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
        Assert.That((await List()).Items, Has.Length.EqualTo(1));
        var detail = await Detail(alert.Id);
        Assert.That(detail.TriggerReading.Id, Is.EqualTo(initial.TriggerReading.Id));
        Assert.That(detail.Alert.ObservedValue, Is.EqualTo(initial.Alert.ObservedValue));
        Assert.That(detail.Alert.RaisedAtUtc, Is.EqualTo(initial.Alert.RaisedAtUtc));
    }

    [Test]
    public async Task OperatorAcknowledgementRecordsServerIdentityAndIsIdempotent()
    {
        var alert = await Trigger();
        using var first = await Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion, AcknowledgedByUserId = "forged-user" });
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var acknowledged = (await Detail(alert.Id)).Alert;
        Assert.That(acknowledged.Status, Is.EqualTo("Acknowledged"));
        Assert.That(acknowledged.AcknowledgedByUserId, Is.EqualTo(_operatorId));
        Assert.That(acknowledged.AcknowledgedAtUtc, Is.Not.Null);
        using var repeated = await Post(_supervisor, $"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion });
        Assert.That(repeated.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var after = (await Detail(alert.Id)).Alert;
        Assert.That(after.AcknowledgedByUserId, Is.EqualTo(_operatorId));
        Assert.That(after.AcknowledgedAtUtc, Is.EqualTo(acknowledged.AcknowledgedAtUtc));
        Assert.That((await List()).Items, Has.Length.EqualTo(1));
    }

    [Test]
    public async Task MissingAntiforgeryTokenCannotAcknowledge()
    {
        var alert = await Trigger();
        using var response = await _operator.PostAsJsonAsync($"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await Detail(alert.Id)).Alert.Status, Is.EqualTo("Active"));
    }

    [Test]
    public async Task StaleAndMalformedVersionsAreRejectedWithoutChangingAlert()
    {
        var alert = await Trigger();
        using var stale = await Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { RowVersion = Convert.ToBase64String(new byte[8]) });
        using var malformed = await Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { RowVersion = "not-base64" });
        Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(malformed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await Detail(alert.Id)).Alert.Status, Is.EqualTo("Active"));
    }

    [Test]
    public async Task NormalReadingsDoNotAutomaticallyCloseAnOpenAlert()
    {
        var alert = await Trigger();
        using var normal = await Post(_supervisor, $"/api/simulation/machines/{_machineId}/scenario", new { Scenario = "Normal" });
        Assert.That(normal.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var detail = await Detail(alert.Id);
        Assert.That(detail.CurrentCondition, Is.EqualTo("Normal"));
        Assert.That(detail.Alert.Status, Is.EqualTo("Active"));
        Assert.That((await List()).Items, Has.Length.EqualTo(1));
    }

    [Test]
    public async Task ClosedAlertCannotBeAcknowledgedAndLaterBreachCreatesNewAlert()
    {
        var alert = await Trigger();
        await using (var database = Database())
        {
            var stored = await database.Alerts.SingleAsync(candidate => candidate.Id == alert.Id);
            stored.Status = AlertStatus.Closed;
            stored.ClosedAtUtc = DateTimeOffset.UtcNow;
            await database.SaveChangesAsync();
        }
        var closed = await Detail(alert.Id);
        using var response = await Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { closed.Alert.RowVersion });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        var next = await Trigger();
        Assert.That(next.Id, Is.Not.EqualTo(alert.Id));
    }

    [Test]
    public async Task SimultaneousAcknowledgementsPreserveOneActorAndTimestamp()
    {
        var alert = await Trigger();
        var responses = await Task.WhenAll(
            Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion }),
            Post(_supervisor, $"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion }));
        foreach (var response in responses) { Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent)); response.Dispose(); }
        var detail = await Detail(alert.Id);
        Assert.That(detail.Alert.Status, Is.EqualTo("Acknowledged"));
        Assert.That(detail.Alert.AcknowledgedAtUtc, Is.Not.Null);
        Assert.That(detail.Alert.AcknowledgedByUserId, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public async Task ListFiltersAndLimitsAreValidated()
    {
        await Trigger();
        using var invalidStatus = await _operator.GetAsync("/api/alerts?status=Unexpected");
        using var invalidLimit = await _operator.GetAsync("/api/alerts?limit=0");
        Assert.That(invalidStatus.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(invalidLimit.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        var empty = await _operator.GetFromJsonAsync<AlertList>($"/api/alerts?machineId={Guid.NewGuid()}");
        Assert.That(empty!.Items, Is.Empty);
        var page = await _operator.GetFromJsonAsync<AlertList>($"/api/alerts?machineId={_machineId}&limit=1");
        Assert.That(page!.Items, Has.Length.EqualTo(1));
        Assert.That(page.Total, Is.EqualTo(1));
    }

    private sealed record Account(string Email, string Password, string Role);
    private sealed record TokenResponse(string Token);
    private sealed record AlertView(Guid Id, string Status, decimal ObservedValue, string RowVersion, DateTimeOffset RaisedAtUtc, DateTimeOffset? AcknowledgedAtUtc, string? AcknowledgedByUserId);
    private sealed record AlertList(AlertView[] Items, int Total);
    private sealed record SourceReading(long Id);
    private sealed record AlertDetail(AlertView Alert, SourceReading TriggerReading, string CurrentCondition);
}
