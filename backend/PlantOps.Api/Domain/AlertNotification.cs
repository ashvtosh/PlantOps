namespace PlantOps.Api.Domain;

public enum NotificationState { Pending, Sending, Sent, Failed }

public sealed class AlertNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AlertId { get; set; }
    public Alert? Alert { get; set; }
    public string PayloadJson { get; set; } = string.Empty;
    public NotificationState State { get; set; } = NotificationState.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset NextAttemptAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public int? LastStatusCode { get; set; }
    public string? LastError { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
