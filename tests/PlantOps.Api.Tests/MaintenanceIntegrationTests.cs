using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Controllers;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Integration"), NonParallelizable]
public sealed class MaintenanceIntegrationTests
{
    private HttpClient _supervisor = null!;
    private HttpClient _operator = null!;
    private string _connection = null!;
    private string _supervisorId = null!;
    private Guid _machineId;

    [OneTimeSetUp]
    public async Task Configure()
    {
        var url = Environment.GetEnvironmentVariable("PLANTOPS_TEST_BASE_URL");
        var accountFile = Environment.GetEnvironmentVariable("PLANTOPS_TEST_ACCOUNTS");
        if (url is null || accountFile is null) Assert.Ignore("Run scripts/test-authentication.ps1 for real API/SQL verification.");
        var uri = new Uri(url!);
        Assert.That(uri.IsLoopback, Is.True);
        using var settings = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("PLANTOPS_TEST_SETTINGS")!));
        _connection = settings.RootElement.GetProperty("ConnectionStrings").GetProperty("PlantOps").GetString()!;
        var accounts = JsonSerializer.Deserialize<Account[]>(File.ReadAllText(accountFile!), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        _supervisor = await Login(uri, accounts.Single(account => account.Role == "Supervisor"));
        _operator = await Login(uri, accounts.Single(account => account.Role == "Operator"));
        _supervisorId = (await _supervisor.GetFromJsonAsync<UserSession>("/api/auth/me"))!.Id;
    }
    private PlantOpsDbContext Database() => new(new DbContextOptionsBuilder<PlantOpsDbContext>().UseSqlServer(_connection).Options);
    private static async Task<HttpClient> Login(Uri uri, Account account)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = uri };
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
    private async Task Scenario(string scenario)
    {
        using var response = await Post(_supervisor, $"/api/simulation/machines/{_machineId}/scenario", new { Scenario = scenario });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }
    private async Task<AlertView> Trigger()
    {
        await Scenario("HighTemperature");
        var result = await _supervisor.GetFromJsonAsync<AlertList>($"/api/alerts?machineId={_machineId}");
        return result!.Items.Single();
    }
    private async Task<AlertDetail> Alert(Guid id) => (await _supervisor.GetFromJsonAsync<AlertDetail>($"/api/alerts/{id}"))!;
    private async Task<WorkView> Work(Guid id) => (await _supervisor.GetFromJsonAsync<WorkView>($"/api/maintenance/{id}"))!;
    private async Task<WorkView> Create(Guid? alertId = null)
    {
        using var response = await Post(_supervisor, "/api/maintenance", new { MachineId = _machineId, AlertId = alertId, Title = "Inspect cooling fan", Description = "Check fan and cooling path.", CreatedByUserId = "forged-user" });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(response.Headers.Location, Is.Not.Null);
        return (await response.Content.ReadFromJsonAsync<WorkView>())!;
    }
    private async Task Start(WorkView work)
    {
        using var response = await Post(_supervisor, $"/api/maintenance/{work.Id}/start", new { work.RowVersion });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }
    private async Task Complete(WorkView work, string notes = "Cooling fan inspected and repaired.")
    {
        using var response = await Post(_supervisor, $"/api/maintenance/{work.Id}/complete", new { work.RowVersion, Notes = notes });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }
    private async Task Acknowledge(AlertView alert)
    {
        using var response = await Post(_operator, $"/api/alerts/{alert.Id}/acknowledge", new { alert.RowVersion });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }
    private async Task<HttpResponseMessage> Close(AlertView alert, string notes = "Verified normal running readings after repair.") =>
        await Post(_supervisor, $"/api/alerts/{alert.Id}/close", new { alert.RowVersion, Notes = notes });

    [SetUp]
    public async Task CreateMachine()
    {
        await using var database = Database();
        var machine = new Machine { Code = "WORK-TEST-" + Guid.NewGuid().ToString("N")[..10], Name = "Temporary maintenance test machine", Location = "Integration tests", IsSimulated = true, SimulationScenario = SimulationScenario.None,
            MinTemperatureC = 20, MaxTemperatureC = 80, MinPressureBar = 0, MaxPressureBar = 5, MinSpeedRpm = 200, MaxSpeedRpm = 1800 };
        _machineId = machine.Id;
        database.Machines.Add(machine);
        await database.SaveChangesAsync();
    }
    [TearDown]
    public async Task RemoveMachine()
    {
        await using var database = Database();
        await TestDataCleanup.RemoveMachineAsync(database, _machineId);
    }
    [OneTimeTearDown]
    public void DisposeClients() { _supervisor?.Dispose(); _operator?.Dispose(); }

    [Test]
    public async Task OperatorCanReadButCannotMutateWorkOrCloseAlerts()
    {
        var work = await Create();
        using var read = await _operator.GetAsync($"/api/maintenance/{work.Id}");
        using var create = await Post(_operator, "/api/maintenance", new { MachineId = _machineId, Title = "Valid title", Description = "Valid description" });
        using var start = await Post(_operator, $"/api/maintenance/{work.Id}/start", new { work.RowVersion });
        using var complete = await Post(_operator, $"/api/maintenance/{work.Id}/complete", new { work.RowVersion, Notes = "Work complete." });
        using var close = await Post(_operator, $"/api/alerts/{Guid.NewGuid()}/close", new { RowVersion = work.RowVersion, Notes = "Valid closure notes." });
        Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var response in new[] { create, start, complete, close }) Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task WorkLifecycleRecordsActorsAndDoesNotRestartMachineAutomatically()
    {
        var work = await Create();
        Assert.That(work.Status, Is.EqualTo("Open"));
        Assert.That(work.CreatedByUserId, Is.EqualTo(_supervisorId));
        await Start(work);
        var started = await Work(work.Id);
        Assert.That(started.Status, Is.EqualTo("InProgress"));
        Assert.That(started.StartedByUserId, Is.EqualTo(_supervisorId));
        Assert.That(started.StartedAtUtc, Is.Not.Null);
        using var blocked = await Post(_supervisor, $"/api/simulation/machines/{_machineId}/scenario", new { Scenario = "Normal" });
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Complete(started);
        var completed = await Work(work.Id);
        Assert.That(completed.Status, Is.EqualTo("Completed"));
        Assert.That(completed.CompletedByUserId, Is.EqualTo(_supervisorId));
        Assert.That(completed.CompletedAtUtc, Is.Not.Null);
        Assert.That(completed.CompletionNotes, Is.EqualTo("Cooling fan inspected and repaired."));
        var machine = await _supervisor.GetFromJsonAsync<MachineView>($"/api/machines/{_machineId}");
        Assert.That(machine!.Status, Is.EqualTo("UnderMaintenance"));
        await Scenario("Normal");
    }

    [Test]
    public async Task CompletionCannotSkipStartAndRepeatedUpdatesKeepOriginalAudit()
    {
        var work = await Create();
        using var skipped = await Post(_supervisor, $"/api/maintenance/{work.Id}/complete", new { work.RowVersion, Notes = "Cannot skip starting work." });
        Assert.That(skipped.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Start(work);
        var firstStart = await Work(work.Id);
        await Start(work);
        Assert.That((await Work(work.Id)).StartedAtUtc, Is.EqualTo(firstStart.StartedAtUtc));
        await Complete(firstStart);
        var firstCompletion = await Work(work.Id);
        await Complete(firstStart, "A later retry must not overwrite audit notes.");
        var after = await Work(work.Id);
        Assert.That(after.CompletedAtUtc, Is.EqualTo(firstCompletion.CompletedAtUtc));
        Assert.That(after.CompletionNotes, Is.EqualTo(firstCompletion.CompletionNotes));
        using var restart = await Post(_supervisor, $"/api/maintenance/{work.Id}/start", new { after.RowVersion });
        Assert.That(restart.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task LinkedWorkMustUseTheSameMachineAsItsAlert()
    {
        var alert = await Trigger();
        await using var database = Database();
        var anotherMachine = await database.Machines.Where(machine => machine.Id != _machineId).Select(machine => machine.Id).FirstAsync();
        using var response = await Post(_supervisor, "/api/maintenance", new { MachineId = anotherMachine, AlertId = alert.Id, Title = "Mismatched work", Description = "This must be rejected." });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task FullLinkedWorkflowRequiresCompletedWorkAndNormalReadingsBeforeClosure()
    {
        var alert = await Trigger();
        await Acknowledge(alert);
        var work = await Create(alert.Id);
        await Scenario("Normal");
        var acknowledged = (await Alert(alert.Id)).Alert;
        using var incomplete = await Close(acknowledged);
        Assert.That(incomplete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Start(work);
        await Complete(await Work(work.Id));
        using var notRunning = await Close((await Alert(alert.Id)).Alert);
        Assert.That(notRunning.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Scenario("Normal");
        var ready = await Alert(alert.Id);
        Assert.That(ready.CanClose, Is.True);
        using var close = await Close(ready.Alert);
        Assert.That(close.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var closed = await Alert(alert.Id);
        Assert.That(closed.Alert.Status, Is.EqualTo("Closed"));
        Assert.That(closed.Alert.ClosedByUserId, Is.EqualTo(_supervisorId));
        Assert.That(closed.Alert.ClosedAtUtc, Is.Not.Null);
        Assert.That(closed.Alert.ClosureNotes, Is.EqualTo("Verified normal running readings after repair."));
        using var repeat = await Close(ready.Alert, "Retry must preserve original closure notes.");
        Assert.That(repeat.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await Alert(alert.Id)).Alert.ClosureNotes, Is.EqualTo(closed.Alert.ClosureNotes));
    }

    [Test]
    public async Task ClosureRequiresAcknowledgementAndMayBeDoneWithoutMaintenanceIfNoWorkIsPending()
    {
        var alert = await Trigger();
        await Scenario("Normal");
        using var active = await Close(alert);
        Assert.That(active.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Acknowledge(alert);
        using var success = await Close((await Alert(alert.Id)).Alert);
        Assert.That(success.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }

    [Test]
    public async Task AnOngoingBreachCannotBeClosed()
    {
        var alert = await Trigger();
        await Acknowledge(alert);
        using var response = await Close((await Alert(alert.Id)).Alert);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Alert(alert.Id)).Alert.Status, Is.EqualTo("Acknowledged"));
    }

    [Test]
    public async Task MissingAntiforgeryAndWhitespaceOnlyWorkAreRejected()
    {
        using var missing = await _supervisor.PostAsJsonAsync("/api/maintenance", new { MachineId = _machineId, Title = "Valid title", Description = "Valid description" });
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var blank = await Post(_supervisor, "/api/maintenance", new { MachineId = _machineId, Title = "  a  ", Description = "Valid description" });
        Assert.That(blank.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task StaleWorkAndAlertVersionsAreRejected()
    {
        var work = await Create();
        using var staleWork = await Post(_supervisor, $"/api/maintenance/{work.Id}/start", new { RowVersion = Convert.ToBase64String(new byte[8]) });
        Assert.That(staleWork.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        var alert = await Trigger();
        await Acknowledge(alert);
        await Scenario("Normal");
        using var staleAlert = await Close(alert);
        Assert.That(staleAlert.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task ClosedAlertsCannotReceiveNewLinkedWork()
    {
        var alert = await Trigger();
        await Acknowledge(alert);
        await Scenario("Normal");
        using var close = await Close((await Alert(alert.Id)).Alert);
        Assert.That(close.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var response = await Post(_supervisor, "/api/maintenance", new { MachineId = _machineId, AlertId = alert.Id, Title = "Too late", Description = "Closed incidents must remain closed." });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task EveryInProgressWorkRecordMustFinishBeforeMachineCanResume()
    {
        var first = await Create();
        var second = await Create();
        await Start(first); await Start(second);
        await Complete(await Work(first.Id));
        using var blocked = await Post(_supervisor, $"/api/simulation/machines/{_machineId}/scenario", new { Scenario = "Normal" });
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Complete(await Work(second.Id));
        await Scenario("Normal");
    }

    [Test]
    public async Task ListFiltersAndMissingResourcesAreHandled()
    {
        var work = await Create();
        var filtered = await _operator.GetFromJsonAsync<WorkList>($"/api/maintenance?machineId={_machineId}&status=Open&limit=1");
        Assert.That(filtered!.Items.Single().Id, Is.EqualTo(work.Id));
        using var invalid = await _operator.GetAsync("/api/maintenance?limit=0");
        using var absent = await _operator.GetAsync($"/api/maintenance/{Guid.NewGuid()}");
        Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(absent.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    private sealed record Account(string Email, string Password, string Role);
    private sealed record TokenResponse(string Token);
    private sealed record MachineView(string Status);
    private sealed record WorkView(Guid Id, string Status, string CreatedByUserId, string? StartedByUserId, DateTimeOffset? StartedAtUtc, string? CompletedByUserId, DateTimeOffset? CompletedAtUtc, string? CompletionNotes, string RowVersion);
    private sealed record WorkList(WorkView[] Items);
    private sealed record AlertView(Guid Id, string Status, string RowVersion, string? ClosedByUserId, DateTimeOffset? ClosedAtUtc, string? ClosureNotes);
    private sealed record AlertList(AlertView[] Items);
    private sealed record AlertDetail(AlertView Alert, bool CanClose);
}
