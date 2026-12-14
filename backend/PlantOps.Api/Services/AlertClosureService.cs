using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed class AlertClosureService(PlantOpsDbContext database, PlantOperationGate gate, TimeProvider clock)
{
    public async Task CloseAsync(Guid id, byte[] expectedVersion, string notes, string userId, CancellationToken cancellationToken)
    {
        notes = WorkflowText.Require(notes, 5, 2000, "Closure notes");
        await gate.WaitAsync(cancellationToken);
        try
        {
            var alert = await database.Alerts.SingleOrDefaultAsync(alert => alert.Id == id, cancellationToken)
                ?? throw new WorkflowException("Alert not found.", 404);
            if (alert.Status == AlertStatus.Closed) return;
            if (!alert.RowVersion.SequenceEqual(expectedVersion)) throw new WorkflowException("This alert changed. Refresh before retrying.");
            var machine = await database.Machines.AsNoTracking().SingleAsync(machine => machine.Id == alert.MachineId, cancellationToken);
            var latest = await database.TelemetryReadings.AsNoTracking().Where(reading => reading.MachineId == alert.MachineId)
                .OrderByDescending(reading => reading.RecordedAtUtc).ThenByDescending(reading => reading.Id).FirstOrDefaultAsync(cancellationToken);
            var hasIncompleteWork = await database.MaintenanceRecords.AnyAsync(record => record.AlertId == id && record.Status != MaintenanceStatus.Completed, cancellationToken);
            var reason = AlertClosureRules.Validate(alert, machine, latest, hasIncompleteWork, clock.GetUtcNow());
            if (reason is not null) throw new WorkflowException(reason);
            database.Entry(alert).Property(candidate => candidate.RowVersion).OriginalValue = expectedVersion;
            alert.Status = AlertStatus.Closed;
            alert.ClosedAtUtc = clock.GetUtcNow();
            alert.ClosedByUserId = userId;
            alert.ClosureNotes = notes.Trim();
            try { await database.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { throw new WorkflowException("This alert changed. Refresh before retrying."); }
        }
        finally { gate.Release(); }
    }
}
