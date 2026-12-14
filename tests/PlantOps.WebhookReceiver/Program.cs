using System.Collections.Concurrent;
using System.Text.Json;
using System.IO.Compression;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment()) throw new InvalidOperationException("This loopback receiver is for development tests only.");
var app = builder.Build();
var events = new ConcurrentQueue<CapturedEvent>();
var attempts = new ConcurrentDictionary<string, int>();
var telemetry = new ConcurrentQueue<JsonElement>();
app.MapGet("/telemetry", () => telemetry.ToArray());
app.MapPost("/v2.1/track", CaptureTelemetry);
app.MapPost("/v2/track", CaptureTelemetry);
async Task<IResult> CaptureTelemetry(HttpContext context)
{
    var compressed = context.Request.Headers.ContentEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);
    using var reader = new StreamReader(compressed ? new GZipStream(context.Request.Body, CompressionMode.Decompress, leaveOpen:true) : context.Request.Body);
    var text = await reader.ReadToEndAsync(context.RequestAborted);
    var count = 0;
    foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
    {
        using var document = JsonDocument.Parse(line);
        var records = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        foreach (var record in records) { telemetry.Enqueue(record.Clone()); count++; }
    }
    while (telemetry.Count > 1000) telemetry.TryDequeue(out _);
    return Results.Json(new { itemsReceived=count, itemsAccepted=count, errors=Array.Empty<object>() });
}
app.MapGet("/health", () => "Healthy");
app.MapGet("/events", (string code) => events.Where(item => item.MachineCode == code).ToArray());
app.MapPost("/receive", async (HttpContext context) =>
{
    using var reader = new StreamReader(context.Request.Body);
    var body = await reader.ReadToEndAsync(context.RequestAborted);
    using var payload = JsonDocument.Parse(body);
    var code = payload.RootElement.GetProperty("machine").GetProperty("code").GetString()!;
    var eventId = payload.RootElement.GetProperty("eventId").GetGuid();
    var eventType = payload.RootElement.GetProperty("eventType").GetString()!;
    var count = attempts.AddOrUpdate(code, 1, (_, previous) => previous + 1);
    events.Enqueue(new(eventId, code, eventType, context.Request.Headers["Idempotency-Key"].ToString(), body, DateTimeOffset.UtcNow));
    while (events.Count > 1000) events.TryDequeue(out _);
    if (code.StartsWith("HOOK-PERM-", StringComparison.Ordinal)) return Results.StatusCode(400);
    if (code.StartsWith("HOOK-EXHAUST-", StringComparison.Ordinal) || code.StartsWith("HOOK-RETRY-", StringComparison.Ordinal) && count == 1)
    {
        context.Response.Headers.RetryAfter = "1";
        return Results.StatusCode(503);
    }
    return Results.Ok(new { received = true });
});
app.Run();

public sealed record CapturedEvent(Guid EventId, string MachineCode, string EventType, string IdempotencyKey, string Body, DateTimeOffset ReceivedAtUtc);
