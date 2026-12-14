using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public static class MaintenanceRules
{
    public static bool CanStart(MaintenanceStatus status) => status == MaintenanceStatus.Open;
    public static bool CanComplete(MaintenanceStatus status) => status == MaintenanceStatus.InProgress;
}

public static class AlertClosureRules
{
    public static string? Validate(Alert alert, Machine machine, TelemetryReading? latest, bool hasIncompleteLinkedWork, DateTimeOffset now)
    {
        if (alert.Status != AlertStatus.Acknowledged) return "Acknowledge the alert before closing it.";
        if (hasIncompleteLinkedWork) return "Complete all maintenance work linked to this alert before closing it.";
        if (latest is null || now - latest.RecordedAtUtc > TimeSpan.FromSeconds(30) || latest.RecordedAtUtc > now.AddSeconds(5))
            return "A recent machine reading is required before closing this alert.";
        if (machine.Status != MachineStatus.Running || latest.Status != MachineStatus.Running || TelemetryEvaluator.Evaluate(machine, latest).Count != 0)
            return "Restore normal running readings before closing this alert.";
        return null;
    }
}

public static class WorkflowText
{
    public static string Require(string value, int minimum, int maximum, string field)
    {
        var trimmed = value.Trim();
        if (trimmed.Length < minimum || trimmed.Length > maximum)
            throw new WorkflowException($"{field} must contain {minimum}–{maximum} characters after trimming.", 400);
        return trimmed;
    }
}
