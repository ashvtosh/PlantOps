using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Integration"), NonParallelizable]
public sealed class MachineIntegrationTests
{
    private Uri _baseUri = null!;
    private Account[] _accounts = [];

    [OneTimeSetUp]
    public void Configure()
    {
        var url = Environment.GetEnvironmentVariable("PLANTOPS_TEST_BASE_URL");
        var file = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS");
        if (url is null || file is null) Assert.Ignore("Use scripts/test-authentication.ps1 for real API/database integration tests.");
        _baseUri = new Uri(url!);
        Assert.That(_baseUri.IsLoopback, Is.True);
        _accounts = JsonSerializer.Deserialize<Account[]>(File.ReadAllText(file!), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private async Task<HttpClient> Login(string role)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = _baseUri };
        var account = _accounts.Single(candidate => candidate.Role == role);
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

    [Test]
    public async Task AnonymousCannotReadMachines()
    {
        using var client = new HttpClient { BaseAddress = _baseUri };
        foreach (var endpoint in new[] { "/api/dashboard", "/api/machines" })
        {
            using var response = await client.GetAsync(endpoint);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
    }

    [Test]
    public async Task OperatorCanReadPersistedMachinesAndBoundedHistory()
    {
        using var client = await Login("Operator");
        var dashboard = await client.GetFromJsonAsync<DashboardResponse>("/api/dashboard");
        Assert.That(dashboard!.Machines.Select(machine => machine.Code), Does.Contain("TP-002").And.Contain("MX-001"));
        Assert.That(dashboard.Machines.All(machine => machine.Latest is not null), Is.True);
        var id = dashboard.Machines[0].Id;
        var history = await client.GetFromJsonAsync<ReadingView[]>($"/api/machines/{id}/telemetry?limit=10");
        Assert.That(history, Has.Length.InRange(1, 10));
        Assert.That(history!.Select(reading => reading.RecordedAtUtc), Is.Ordered.Ascending);
        using var invalidLimit = await client.GetAsync($"/api/machines/{id}/telemetry?limit=121");
        Assert.That(invalidLimit.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var notFound = await client.GetAsync($"/api/machines/{Guid.NewGuid()}/telemetry");
        Assert.That(notFound.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task OperatorCannotChangeOrGenerateSimulationReadings()
    {
        using var client = await Login("Operator");
        var machines = await client.GetFromJsonAsync<MachineView[]>("/api/machines");
        using var generate = await Post(client, "/api/simulation/generate", new { });
        using var change = await Post(client, $"/api/simulation/machines/{machines![0].Id}/scenario", new { Scenario = "HighTemperature" });
        Assert.That(generate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task SupervisorScenarioChangesPersistAndAffectReadings()
    {
        using var client = await Login("Supervisor");
        var machines = await client.GetFromJsonAsync<MachineView[]>("/api/machines");
        var machine = machines!.Single(candidate => candidate.Code == "TP-002");
        try
        {
            using var hot = await Post(client, $"/api/simulation/machines/{machine.Id}/scenario", new { Scenario = "HighTemperature" });
            Assert.That(hot.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            var detail = await client.GetFromJsonAsync<MachineView>($"/api/machines/{machine.Id}");
            Assert.That(detail!.Condition, Is.EqualTo("Attention"));
            Assert.That(detail.SimulationScenario, Is.EqualTo("HighTemperature"));
            using var normal = await Post(client, $"/api/simulation/machines/{machine.Id}/scenario", new { Scenario = "Normal" });
            Assert.That(normal.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            var recovered = await client.GetFromJsonAsync<MachineView>($"/api/machines/{machine.Id}");
            Assert.That(recovered!.Condition, Is.EqualTo("Normal"));
            using var maintenance = await Post(client, $"/api/simulation/machines/{machine.Id}/scenario", new { Scenario = "Maintenance" });
            Assert.That(maintenance.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            var stopped = await client.GetFromJsonAsync<MachineView>($"/api/machines/{machine.Id}");
            Assert.That(stopped!.Latest!.SpeedRpm, Is.Zero);
            Assert.That(stopped.Condition, Is.EqualTo("Maintenance"));
        }
        finally
        {
            using var restore = await Post(client, $"/api/simulation/machines/{machine.Id}/scenario", new { Scenario = machine.SimulationScenario });
            Assert.That(restore.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        }
    }

    [Test]
    public async Task InvalidScenarioIsRejected()
    {
        using var client = await Login("Supervisor");
        var machines = await client.GetFromJsonAsync<MachineView[]>("/api/machines");
        foreach (var scenario in new[] { "None", "UnknownScenario" })
        {
            using var response = await Post(client, $"/api/simulation/machines/{machines![0].Id}/scenario", new { Scenario = scenario });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }
    }

    [Test]
    public async Task ManualGenerationAppendsReadings()
    {
        using var client = await Login("Supervisor");
        var before = await client.GetFromJsonAsync<MachineView[]>("/api/machines");
        var target = before!.Single(machine => machine.Code == "MX-001");
        using var generated = await Post(client, "/api/simulation/generate", new { });
        Assert.That(generated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var after = await client.GetFromJsonAsync<MachineView[]>("/api/machines");
        Assert.That(after!.Single(machine => machine.Id == target.Id).Latest!.Id, Is.GreaterThan(target.Latest!.Id));
    }

    private sealed record Account(string Email, string Password, string Role);
    private sealed record TokenResponse(string Token);
    private sealed record ReadingView(long Id, decimal TemperatureC, decimal PressureBar, decimal SpeedRpm, DateTimeOffset RecordedAtUtc);
    private sealed record MachineView(Guid Id, string Code, string Condition, string SimulationScenario, ReadingView? Latest);
    private sealed record DashboardResponse(MachineView[] Machines);
}
