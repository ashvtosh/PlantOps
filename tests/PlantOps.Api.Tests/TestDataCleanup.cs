using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Tests;

internal static class TestDataCleanup
{
    public static async Task RemoveMachineAsync(PlantOpsDbContext database, Guid id)
    {
        // Retain the parent row lock until all dependent rows and the machine are removed.
        // This prevents a simulator from inserting between separate cleanup statements.
        await using var transaction = await database.Database.BeginTransactionAsync();
        await database.Machines.Where(machine => machine.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(machine => machine.SimulationScenario, SimulationScenario.None));
        await database.MaintenanceRecords.Where(record => record.MachineId == id).ExecuteDeleteAsync();
        await database.Alerts.Where(alert => alert.MachineId == id).ExecuteDeleteAsync();
        await database.TelemetryReadings.Where(reading => reading.MachineId == id).ExecuteDeleteAsync();
        await database.Machines.Where(machine => machine.Id == id).ExecuteDeleteAsync();
        await transaction.CommitAsync();
    }

    public static async Task RemoveAbandonedMachinesAsync(PlantOpsDbContext database)
    {
        var abandoned = await database.Machines.AsNoTracking().Where(machine => machine.Location == "Integration tests"
            && (machine.Code.StartsWith("ALERT-TEST-") || machine.Code.StartsWith("WORK-TEST-") || machine.Code.StartsWith("HOOK-"))
            && machine.Name.StartsWith("Temporary ")).Select(machine => machine.Id).ToListAsync();
        foreach (var id in abandoned) await RemoveMachineAsync(database, id);
    }
}
