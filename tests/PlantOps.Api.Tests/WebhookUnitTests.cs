using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;
using PlantOps.Api.Services;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Unit")]
public sealed class WebhookUnitTests
{
    [TestCase(200, true, false)]
    [TestCase(204, true, false)]
    [TestCase(302, false, false)]
    [TestCase(400, false, false)]
    [TestCase(401, false, false)]
    [TestCase(404, false, false)]
    [TestCase(410, false, false)]
    [TestCase(408, false, true)]
    [TestCase(425, false, true)]
    [TestCase(429, false, true)]
    [TestCase(500, false, true)]
    [TestCase(503, false, true)]
    public async Task HttpStatusControlsDeliveryOutcome(int status, bool success, bool retryable)
    {
        using var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using var client = new HttpClient(handler);
        var transport = new HttpWebhookTransport(client, Options.Create(new WebhookOptions { Endpoint = "https://receiver.example.test/hook" }));
        var result = await transport.SendAsync(Guid.NewGuid(), "{}", CancellationToken.None);
        Assert.That(result.Success, Is.EqualTo(success));
        Assert.That(result.Retryable, Is.EqualTo(retryable));
    }

    [Test]
    public async Task RequestsCarryStableEventIdAndJsonPayload()
    {
        var eventId = Guid.NewGuid();
        using var handler = new StubHandler(async (request, cancellationToken) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Headers.GetValues("Idempotency-Key").Single(), Is.EqualTo(eventId.ToString()));
            Assert.That(request.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
            Assert.That(await request.Content.ReadAsStringAsync(cancellationToken), Is.EqualTo("{\"test\":true}"));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        var transport = new HttpWebhookTransport(client, Options.Create(new WebhookOptions { Endpoint = "https://receiver.example.test/hook" }));
        Assert.That((await transport.SendAsync(eventId, "{\"test\":true}", CancellationToken.None)).Success, Is.True);
    }

    [Test]
    public async Task NetworkErrorsDoNotExposeSecretReceiverPath()
    {
        using var handler = new StubHandler((_, _) => throw new HttpRequestException("Connection to https://example.test/PRIVATE-TOKEN failed"));
        using var client = new HttpClient(handler);
        var transport = new HttpWebhookTransport(client, Options.Create(new WebhookOptions { Endpoint = "https://receiver.example.test/hook" }));
        var result = await transport.SendAsync(Guid.NewGuid(), "{}", CancellationToken.None);
        Assert.That(result.Retryable, Is.True);
        Assert.That(result.Error, Does.Not.Contain("PRIVATE-TOKEN").And.Not.Contain("https://"));
    }

    [Test]
    public async Task TimeoutIsRetryableButCallerCancellationPropagates()
    {
        using var handler = new StubHandler((_, _) => throw new TaskCanceledException());
        using var client = new HttpClient(handler);
        var transport = new HttpWebhookTransport(client, Options.Create(new WebhookOptions { Endpoint = "https://receiver.example.test/hook" }));
        Assert.That((await transport.SendAsync(Guid.NewGuid(), "{}", CancellationToken.None)).Retryable, Is.True);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => transport.SendAsync(Guid.NewGuid(), "{}", cancellation.Token));
    }

    [Test]
    public async Task RetryAfterIsPassedToTheScheduler()
    {
        using var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler);
        var transport = new HttpWebhookTransport(client, Options.Create(new WebhookOptions { Endpoint = "https://receiver.example.test/hook" }));
        Assert.That((await transport.SendAsync(Guid.NewGuid(), "{}", CancellationToken.None)).RetryAfter, Is.EqualTo(TimeSpan.FromSeconds(90)));
    }

    [TestCase(1, 5)]
    [TestCase(2, 10)]
    [TestCase(10, 300)]
    public void BackoffIsExponentialAndBounded(int attempt, int seconds)
    {
        Assert.That(NotificationRetry.Delay(attempt, 5, null), Is.EqualTo(TimeSpan.FromSeconds(seconds)));
    }

    [Test]
    public void ServerDelayCannotCauseUnboundedRetryWait()
    {
        Assert.That(NotificationRetry.Delay(1, 5, TimeSpan.FromHours(1)), Is.EqualTo(TimeSpan.FromSeconds(300)));
        Assert.That(NotificationRetry.Delay(1, 5, TimeSpan.FromSeconds(90)), Is.EqualTo(TimeSpan.FromSeconds(90)));
    }

    [TestCase("http://example.test/hook", false, false, false)]
    [TestCase("http://127.0.0.1:5085/receive", true, true, true)]
    [TestCase("http://127.0.0.1:5085/receive", false, true, false)]
    [TestCase("http://127.0.0.1:5085/receive", true, false, false)]
    [TestCase("https://receiver.example.test/hook", false, false, true)]
    public void EndpointPolicyRequiresHttpsExceptExplicitDevelopmentLoopback(string endpoint, bool development, bool allowLoopback, bool valid)
    {
        Assert.That(new WebhookOptions { Enabled = true, Endpoint = endpoint, AllowInsecureLoopback = allowLoopback }.IsValid(development), Is.EqualTo(valid));
    }

    [Test]
    public async Task DisabledDispatcherDoesNotAccessDatabaseOrNetwork()
    {
        var scopes = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        var transport = new Mock<IWebhookTransport>(MockBehavior.Strict);
        var dispatcher = new NotificationDispatcher(scopes.Object, transport.Object, Options.Create(new WebhookOptions { Enabled = false }), TimeProvider.System);
        Assert.That(await dispatcher.ProcessBatchAsync(CancellationToken.None), Is.Zero);
        scopes.VerifyNoOtherCalls(); transport.VerifyNoOtherCalls();
    }

    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public void OutboxIsStagedOnlyWhenDeliveryIsEnabled(bool enabled, int expected)
    {
        using var database = new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=True").Options);
        var machine = new Machine { Code = "TEST-001", Name = "Test mixer", MinTemperatureC = 20, MaxTemperatureC = 80 };
        var reading = new TelemetryReading { MachineId = machine.Id, TemperatureC = 85, RecordedAtUtc = DateTimeOffset.UtcNow };
        var alert = AlertCandidateFactory.Create(machine, reading, new MetricBreach("Temperature", 85, 20, 80));
        new AlertRepository(database, Options.Create(new WebhookOptions { Enabled = enabled })).Add(alert);
        Assert.That(database.AlertNotifications.Local, Has.Count.EqualTo(expected));
        if (enabled)
        {
            var delivery = database.AlertNotifications.Local.Single();
            Assert.That(delivery.Alert, Is.SameAs(alert));
            using var payload = JsonDocument.Parse(delivery.PayloadJson);
            Assert.That(payload.RootElement.GetProperty("eventId").GetGuid(), Is.EqualTo(delivery.Id));
            Assert.That(payload.RootElement.GetProperty("machine").GetProperty("code").GetString(), Is.EqualTo(machine.Code));
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
