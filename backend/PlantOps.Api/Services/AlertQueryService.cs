using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;
using Microsoft.Extensions.Options;

namespace PlantOps.Api.Services;

public sealed class AlertDto
{
    public Guid Id { get; init; }
    public Guid MachineId { get; init; }
    public string MachineCode { get; init; } = string.Empty;
    public string MachineName { get; init; } = string.Empty;
    public TelemetryMetric Metric { get; init; }
    public AlertSeverity Severity { get; init; }
    public AlertStatus Status { get; init; }
    public string Message { get; init; } = string.Empty;
    public decimal ObservedValue { get; init; }
    public decimal ThresholdValue { get; init; }
    public DateTimeOffset RaisedAtUtc { get; init; }
    public DateTimeOffset? AcknowledgedAtUtc { get; init; }
    public string? AcknowledgedByUserId { get; init; }
    public string? AcknowledgedByName { get; init; }
    public DateTimeOffset? ClosedAtUtc { get; init; }
    public string? ClosedByUserId { get; init; }
    public string? ClosedByName { get; init; }
    public string? ClosureNotes { get; init; }
    public byte[] RowVersion { get; init; } = [];
}

public sealed class AlertQueryService(PlantOpsDbContext database, TimeProvider clock, MaintenanceQueryService maintenanceQueries, IOptions<WebhookOptions> webhookOptions)
{
    public IQueryable<AlertDto> Query() =>
        from alert in database.Alerts.AsNoTracking()
        join machine in database.Machines.AsNoTracking() on alert.MachineId equals machine.Id
        join user in database.Users.AsNoTracking() on alert.AcknowledgedByUserId equals user.Id into acknowledgedUsers
        from acknowledgedUser in acknowledgedUsers.DefaultIfEmpty()
        join closer in database.Users.AsNoTracking() on alert.ClosedByUserId equals closer.Id into closers
        from closer in closers.DefaultIfEmpty()
        select new AlertDto
        {
            Id = alert.Id, MachineId = machine.Id, MachineCode = machine.Code, MachineName = machine.Name,
            Metric = alert.Metric, Severity = alert.Severity, Status = alert.Status, Message = alert.Message,
            ObservedValue = alert.ObservedValue, ThresholdValue = alert.ThresholdValue, RaisedAtUtc = alert.RaisedAtUtc,
            AcknowledgedAtUtc = alert.AcknowledgedAtUtc, AcknowledgedByUserId = alert.AcknowledgedByUserId,
            AcknowledgedByName = acknowledgedUser == null ? null : acknowledgedUser.DisplayName,
            ClosedAtUtc = alert.ClosedAtUtc, ClosedByUserId = alert.ClosedByUserId,
            ClosedByName = closer == null ? null : closer.DisplayName, ClosureNotes = alert.ClosureNotes, RowVersion = alert.RowVersion
        };

    public async Task<object?> DetailAsync(Guid id, CancellationToken cancellationToken)
    {
        var alert = await Query().SingleOrDefaultAsync(alert => alert.Id == id, cancellationToken);
        if (alert is null) return null;
        var machine = await database.Machines.AsNoTracking().SingleAsync(machine => machine.Id == alert.MachineId, cancellationToken);
        var latest = await database.TelemetryReadings.AsNoTracking().Where(reading => reading.MachineId == alert.MachineId)
            .OrderByDescending(reading => reading.RecordedAtUtc).ThenByDescending(reading => reading.Id).FirstOrDefaultAsync(cancellationToken);
        var source = await database.Alerts.AsNoTracking().Where(candidate => candidate.Id == id)
            .Select(candidate => candidate.SourceReading!).SingleAsync(cancellationToken);
        var work = await maintenanceQueries.Query().Where(record => record.AlertId == id)
            .OrderByDescending(record => record.CreatedAtUtc).ToListAsync(cancellationToken);
        var closureBlockReason = alert.Status == AlertStatus.Closed ? null : AlertClosureRules.Validate(
            new Alert { Status = alert.Status }, machine, latest, work.Any(record => record.Status != MaintenanceStatus.Completed), clock.GetUtcNow());
        var delivery = await database.AlertNotifications.AsNoTracking().SingleOrDefaultAsync(notification => notification.AlertId == id, cancellationToken);
        return new
        {
            alert, triggerReading = MachineQueryService.ToDto(source),
            currentCondition = TelemetryEvaluator.Condition(machine, latest, clock.GetUtcNow()),
            latestReading = latest is null ? null : MachineQueryService.ToDto(latest),
            maintenance = work, canClose = alert.Status != AlertStatus.Closed && closureBlockReason is null, closureBlockReason,
            notification = new
            {
                enabled = webhookOptions.Value.Enabled, id = delivery?.Id,
                status = delivery?.State.ToString() ?? "NotQueued", attempts = delivery?.AttemptCount ?? 0,
                sentAtUtc = delivery?.SentAtUtc, lastAttemptAtUtc = delivery?.LastAttemptAtUtc,
                nextAttemptAtUtc = delivery?.State == NotificationState.Pending ? delivery.NextAttemptAtUtc : (DateTimeOffset?)null,
                lastError = delivery?.LastError
            }
        };
    }
}
