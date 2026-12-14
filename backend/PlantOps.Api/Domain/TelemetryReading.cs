namespace PlantOps.Api.Domain;

public sealed class TelemetryReading
{
    public long Id { get; set; }
    public Guid MachineId { get; set; }
    public decimal TemperatureC { get; set; }
    public decimal PressureBar { get; set; }
    public decimal SpeedRpm { get; set; }
    public MachineStatus Status { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
