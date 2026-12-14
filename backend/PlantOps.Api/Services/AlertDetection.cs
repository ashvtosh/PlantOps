using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;
using Microsoft.Extensions.Options;

namespace PlantOps.Api.Services;

public interface IAlertRepository
{
    Task<IReadOnlySet<TelemetryMetric>> GetOpenMetricsAsync(Guid machineId, CancellationToken cancellationToken);
    void Add(Alert alert);
}

public sealed class AlertRepository(PlantOpsDbContext database, IOptions<WebhookOptions> notifications) : IAlertRepository
{
    public async Task<IReadOnlySet<TelemetryMetric>> GetOpenMetricsAsync(Guid machineId, CancellationToken cancellationToken)
    {
        var saved = await database.Alerts.Where(alert => alert.MachineId == machineId && alert.ClosedAtUtc == null)
            .Select(alert => alert.Metric).ToListAsync(cancellationToken);
        return saved.Concat(database.Alerts.Local.Where(alert => alert.MachineId == machineId && alert.ClosedAtUtc == null)
            .Select(alert => alert.Metric)).ToHashSet();
    }
    public void Add(Alert alert)
    {
        database.Alerts.Add(alert);
        if (!notifications.Value.Enabled) return;
        var machine = alert.Machine ?? throw new InvalidOperationException("Machine context is required for alert notification.");
        var notification = new AlertNotification { AlertId = alert.Id, Alert = alert, CreatedAtUtc = alert.RaisedAtUtc, NextAttemptAtUtc = alert.RaisedAtUtc };
        notification.PayloadJson = WebhookPayload.Create(notification.Id, alert, machine);
        database.AlertNotifications.Add(notification);
    }
}

public interface IAlertDetector
{
    // Stages alerts in the same unit of work as the incoming reading; caller saves both atomically.
    Task<int> DetectAsync(Machine machine, TelemetryReading reading, CancellationToken cancellationToken);
}

public sealed class ThresholdAlertDetector(IAlertRepository repository) : IAlertDetector
{
    public async Task<int> DetectAsync(Machine machine, TelemetryReading reading, CancellationToken cancellationToken)
    {
        var breaches = TelemetryEvaluator.Evaluate(machine, reading);
        if (breaches.Count == 0) return 0;
        var existing = await repository.GetOpenMetricsAsync(machine.Id, cancellationToken);
        var created = 0;
        foreach (var breach in breaches)
        {
            var metric = Enum.Parse<TelemetryMetric>(breach.Metric);
            if (existing.Contains(metric)) continue;
            repository.Add(AlertCandidateFactory.Create(machine, reading, breach));
            created++;
        }
        return created;
    }
}

public static class AlertCandidateFactory
{
    public static Alert Create(Machine machine, TelemetryReading reading, MetricBreach breach)
    {
        var metric = Enum.Parse<TelemetryMetric>(breach.Metric);
        var threshold = breach.Value < breach.Minimum ? breach.Minimum : breach.Maximum;
        var range = breach.Maximum - breach.Minimum;
        var severity = range > 0 && Math.Abs(breach.Value - threshold) / range >= 0.1m ? AlertSeverity.Critical : AlertSeverity.Warning;
        var unit = metric == TelemetryMetric.Temperature ? "°C" : metric == TelemetryMetric.Pressure ? "bar" : "rpm";
        var direction = breach.Value < breach.Minimum ? "below the lower" : "above the upper";
        return new Alert
        {
            MachineId = machine.Id, Machine = machine, TelemetryReadingId = reading.Id, SourceReading = reading,
            Metric = metric, Severity = severity, ObservedValue = breach.Value, ThresholdValue = threshold,
            RaisedAtUtc = reading.RecordedAtUtc,
            Message = FormattableString.Invariant($"{machine.Name}: {breach.Metric} {breach.Value:0.###} {unit} is {direction} limit of {threshold:0.###} {unit}.")
        };
    }
}
