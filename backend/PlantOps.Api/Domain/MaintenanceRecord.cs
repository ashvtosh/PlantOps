namespace PlantOps.Api.Domain;

public enum MaintenanceStatus { Open, InProgress, Completed }

public sealed class MaintenanceRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MachineId { get; set; }
    public Guid? AlertId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public MaintenanceStatus Status { get; set; } = MaintenanceStatus.Open;
    public string CreatedByUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAtUtc { get; set; }
    public string? StartedByUserId { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? CompletedByUserId { get; set; }
    public string? CompletionNotes { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
