using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PlantOps.Api.Domain;
using PlantOps.Api.Observability;
using System.Diagnostics;

namespace PlantOps.Api.Services;

public sealed class WebhookOptions
{
    public bool Enabled { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public int MaxAttempts { get; set; } = 5;
    public int PollSeconds { get; set; } = 5;
    public int TimeoutSeconds { get; set; } = 10;
    public int RetryBaseSeconds { get; set; } = 5;
    public bool AllowInsecureLoopback { get; set; }

    public bool IsValid(bool development)
    {
        if (MaxAttempts is < 1 or > 10 || PollSeconds is < 1 or > 60 || TimeoutSeconds is < 1 or > 30 || RetryBaseSeconds is < 1 or > 60) return false;
        if (!Enabled) return true;
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) return false;
        return uri.Scheme == Uri.UriSchemeHttps || development && AllowInsecureLoopback && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp;
    }
}

public static class WebhookPayload
{
    public static string Create(Guid eventId, Alert alert, Machine machine, bool test = false) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, eventId, eventType = test ? "plantops.webhook.test" : "plantops.alert.raised", test,
        occurredAtUtc = alert.RaisedAtUtc,
        machine = new { machine.Id, machine.Code, machine.Name },
        alert = new { alert.Id, metric = alert.Metric.ToString(), severity = alert.Severity.ToString(), alert.ObservedValue, alert.ThresholdValue, alert.Message }
    }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}

public sealed record WebhookResult(bool Success, bool Retryable, int? StatusCode, string? Error, TimeSpan? RetryAfter = null);
public interface IWebhookTransport
{
    Task<WebhookResult> SendAsync(Guid eventId, string payload, CancellationToken cancellationToken);
}

public sealed class HttpWebhookTransport(HttpClient client, IOptions<WebhookOptions> options) : IWebhookTransport
{
    public async Task<WebhookResult> SendAsync(Guid eventId, string payload, CancellationToken cancellationToken)
    {
        using var activity = PlantOpsTelemetry.Activities.StartActivity("alert.notification.send", ActivityKind.Client);
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.Endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", eventId.ToString());
        request.Headers.Add("X-PlantOps-Event", "alert-notification");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode) return PlantOpsTelemetry.RecordNotification(activity, new(true, false, (int)response.StatusCode, null));
            var retryable = (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)response.StatusCode == 425;
            var retryAfter = response.Headers.RetryAfter?.Delta;
            if (retryAfter is null && response.Headers.RetryAfter?.Date is { } retryDate) retryAfter = retryDate - DateTimeOffset.UtcNow;
            return PlantOpsTelemetry.RecordNotification(activity, new(false, retryable, (int)response.StatusCode, $"Receiver returned HTTP {(int)response.StatusCode}.", retryAfter));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PlantOpsTelemetry.RecordNotification(activity, new(false, true, null, "Webhook request timed out."));
        }
        catch (HttpRequestException)
        {
            // Never log the endpoint URL, response body, or an exception containing a secret path.
            return PlantOpsTelemetry.RecordNotification(activity, new(false, true, null, "Could not connect to the webhook receiver."));
        }
    }
}

public static class NotificationRetry
{
    public static TimeSpan Delay(int attempt, int baseSeconds, TimeSpan? retryAfter)
    {
        var seconds = Math.Min(300, baseSeconds * Math.Pow(2, Math.Clamp(attempt - 1, 0, 10)));
        if (retryAfter.HasValue) seconds = Math.Max(seconds, Math.Clamp(retryAfter.Value.TotalSeconds, 1, 300));
        return TimeSpan.FromSeconds(seconds);
    }
}
