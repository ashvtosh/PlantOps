using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed class MaintenanceWorkflowService(PlantOpsDbContext database, PlantOperationGate gate, IReadingGenerator generator, TimeProvider clock)
{
    public async Task<Guid> CreateAsync(Guid machineId, Guid? alertId, string title, string description, string userId, CancellationToken cancellationToken)
    {
        title = WorkflowText.Require(title, 3, 160, "Title");
        description = WorkflowText.Require(description, 5, 2000, "Description");
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!await database.Machines.AnyAsync(machine => machine.Id == machineId, cancellationToken))
                throw new WorkflowException("Machine not found.", 404);
            if (alertId.HasValue)
            {
                var alert = await database.Alerts.SingleOrDefaultAsync(alert => alert.Id == alertId.Value, cancellationToken);
                if (alert is null) throw new WorkflowException("Linked alert not found.", 404);
                if (alert.MachineId != machineId) throw new WorkflowException("The linked alert must belong to the selected machine.", 400);
                if (alert.Status == AlertStatus.Closed) throw new WorkflowException("New work cannot be linked to a closed alert.");
            }
            var record = new MaintenanceRecord
            {
                MachineId = machineId, AlertId = alertId, Title = title.Trim(), Description = description.Trim(),
                CreatedByUserId = userId, CreatedAtUtc = clock.GetUtcNow()
            };
            database.MaintenanceRecords.Add(record);
            await database.SaveChangesAsync(cancellationToken);
            return record.Id;
        }
        finally { gate.Release(); }
    }

    public async Task StartAsync(Guid id, byte[] expectedVersion, string userId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var record = await FindAsync(id, cancellationToken);
            if (record.Status == MaintenanceStatus.InProgress) return;
            if (!MaintenanceRules.CanStart(record.Status)) throw new WorkflowException("Completed maintenance work cannot be restarted.");
            ExpectVersion(record, expectedVersion);
            var machine = await database.Machines.SingleAsync(machine => machine.Id == record.MachineId, cancellationToken);
            record.Status = MaintenanceStatus.InProgress;
            record.StartedAtUtc = clock.GetUtcNow();
            record.StartedByUserId = userId;
            machine.Status = MachineStatus.UnderMaintenance;
            if (machine.IsSimulated)
            {
                machine.SimulationScenario = SimulationScenario.Maintenance;
                database.TelemetryReadings.Add(generator.Generate(machine, SimulationScenario.Maintenance, clock.GetUtcNow()));
            }
            await SaveAsync(cancellationToken);
        }
        finally { gate.Release(); }
    }

    public async Task CompleteAsync(Guid id, byte[] expectedVersion, string notes, string userId, CancellationToken cancellationToken)
    {
        notes = WorkflowText.Require(notes, 5, 2000, "Completion notes");
        await gate.WaitAsync(cancellationToken);
        try
        {
            var record = await FindAsync(id, cancellationToken);
            if (record.Status == MaintenanceStatus.Completed) return;
            if (!MaintenanceRules.CanComplete(record.Status)) throw new WorkflowException("Start this maintenance work before completing it.");
            ExpectVersion(record, expectedVersion);
            record.Status = MaintenanceStatus.Completed;
            record.CompletedAtUtc = clock.GetUtcNow();
            record.CompletedByUserId = userId;
            record.CompletionNotes = notes.Trim();
            // Completing paperwork does not automatically restart equipment.
            await SaveAsync(cancellationToken);
        }
        finally { gate.Release(); }
    }

    private async Task<MaintenanceRecord> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await database.MaintenanceRecords.SingleOrDefaultAsync(record => record.Id == id, cancellationToken)
        ?? throw new WorkflowException("Maintenance record not found.", 404);

    private void ExpectVersion(MaintenanceRecord record, byte[] expected)
    {
        if (!record.RowVersion.SequenceEqual(expected)) throw new WorkflowException("This maintenance record changed. Refresh before retrying.");
        database.Entry(record).Property(candidate => candidate.RowVersion).OriginalValue = expected;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try { await database.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw new WorkflowException("The work record or machine changed. Refresh before retrying."); }
    }
}
