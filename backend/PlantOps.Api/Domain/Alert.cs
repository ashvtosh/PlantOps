namespace PlantOps.Api.Domain;

public enum TelemetryMetric { Temperature, Pressure, Speed }
public enum AlertSeverity { Warning, Critical }
public enum AlertStatus { Active, Acknowledged, Closed }

public sealed class Alert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MachineId { get; set; }
    public Machine? Machine { get; set; }
    public long TelemetryReadingId { get; set; }
    public TelemetryReading? SourceReading { get; set; }
    public TelemetryMetric Metric { get; set; }
    public AlertSeverity Severity { get; set; }
    public AlertStatus Status { get; set; } = AlertStatus.Active;
    public string Message { get; set; } = string.Empty;
    public decimal ObservedValue { get; set; }
    public decimal ThresholdValue { get; set; }
    public DateTimeOffset RaisedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AcknowledgedAtUtc { get; set; }
    public string? AcknowledgedByUserId { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public string? ClosedByUserId { get; set; }
    public string? ClosureNotes { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
