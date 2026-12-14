using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Resources;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using PlantOps.Api.Services;

namespace PlantOps.Api.Observability;

public static class PlantOpsTelemetry
{
    public const string SourceName = "PlantOps.Operations";
    public static readonly ActivitySource Activities = new(SourceName);
    public static readonly Meter Meter = new(SourceName);
    private static readonly Counter<long> NotificationAttempts = Meter.CreateCounter<long>("plantops.notification.attempts");

    public static bool AddMonitoring(IServiceCollection services, IConfiguration configuration)
    {
        // No SDK/exporters are registered until the operator explicitly enables monitoring.
        if (!configuration.GetValue<bool>("Monitoring:Enabled")) return false;
        var connection = configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Enabled monitoring requires APPLICATIONINSIGHTS_CONNECTION_STRING.");
        var sampling = configuration.GetValue<float?>("Monitoring:SamplingRatio") ?? 0.1f;
        if (sampling is < 0 or > 1) throw new InvalidOperationException("Monitoring sampling ratio must be between zero and one.");
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("PlantOps.Api"))
            .WithTracing(tracing => tracing.AddSource(SourceName).AddProcessor(new PrivateTelemetryProcessor()))
            .UseAzureMonitor(options =>
            {
                options.ConnectionString = connection;
                options.SamplingRatio = sampling;
                options.TracesPerSecond = null;
                options.EnableLiveMetrics = false;
                options.DisableOfflineStorage = true;
                options.EnableTraceBasedLogsSampler = true;
            })
            .WithMetrics(metrics => metrics.AddMeter(SourceName));
        services.Configure<AspNetCoreTraceInstrumentationOptions>(options =>
        {
            options.RecordException = false;
            options.Filter = context => !context.Request.Path.StartsWithSegments("/health");
        });
        services.Configure<HttpClientTraceInstrumentationOptions>(options =>
        {
            // Webhook URLs contain private capability tokens. Use the generic custom span instead.
            options.FilterHttpRequestMessage = _ => false;
            options.RecordException = false;
        });
        return true;
    }

    public static WebhookResult RecordNotification(Activity? activity, WebhookResult result)
    {
        var outcome = result.Success ? "sent" : result.Retryable ? "retryable_failure" : "permanent_failure";
        NotificationAttempts.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        activity?.SetTag("notification.outcome", outcome);
        activity?.SetTag("http.response.status_code", result.StatusCode);
        activity?.SetStatus(result.Success ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
        return result;
    }
}

public sealed class PrivateTelemetryProcessor : BaseProcessor<Activity>
{
    private static bool IsPrivate(string key) => key is "url.full" or "url.path" or "url.query" or "http.url" or "http.target"
        or "db.statement" or "db.query.text" or "client.address" or "network.peer.address" or "http.client_ip"
        || key.StartsWith("enduser.", StringComparison.Ordinal)
        || key.StartsWith("user.", StringComparison.Ordinal)
        || key.StartsWith("http.request.header.", StringComparison.Ordinal)
        || key.StartsWith("http.response.header.", StringComparison.Ordinal);

    public override void OnEnd(Activity activity)
    {
        foreach (var tag in activity.TagObjects.ToArray())
            if (IsPrivate(tag.Key)) activity.SetTag(tag.Key, null);
        // Keep route templates, status and timing, not arbitrary incoming path strings.
        if (activity.Kind == ActivityKind.Server)
            activity.DisplayName = activity.GetTagItem("http.route")?.ToString() ?? "HTTP request";
        if (activity.Status == ActivityStatusCode.Error) activity.SetStatus(ActivityStatusCode.Error);
    }
}
