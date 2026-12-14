using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;
using Microsoft.Data.SqlClient;

namespace PlantOps.Api.Services;

public sealed class SimulatorOptions
{
    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 5;
    public int RetentionHours { get; set; } = 24;
}

public sealed class SimulatorService(IServiceScopeFactory scopeFactory, IReadingGenerator generator, TimeProvider clock, IOptions<SimulatorOptions> options, PlantOperationGate gate)
{
    private int _ticks;

    public async Task<int> GenerateAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) return 0;
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var count = await PersistAsync(async (database, detector) =>
            {
                var machines = await database.Machines.Where(machine => machine.IsSimulated && machine.SimulationScenario != SimulationScenario.None).ToListAsync(cancellationToken);
                foreach (var machine in machines)
                {
                    var reading = generator.Generate(machine, machine.SimulationScenario, now);
                    machine.Status = reading.Status;
                    database.TelemetryReadings.Add(reading);
                    await detector.DetectAsync(machine, reading, cancellationToken);
                }
                await database.SaveChangesAsync(cancellationToken);
                return machines.Count;
            });
            if (++_ticks % 120 == 0)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<PlantOpsDbContext>();
                var cutoff = now.AddHours(-options.Value.RetentionHours);
                await database.TelemetryReadings.Where(reading => reading.ReceivedAtUtc < cutoff
                    && database.Machines.Any(machine => machine.Id == reading.MachineId && machine.IsSimulated)
                    && !database.Alerts.Any(alert => alert.TelemetryReadingId == reading.Id)).ExecuteDeleteAsync(cancellationToken);
            }
            return count;
        }
        finally { gate.Release(); }
    }

    public async Task<bool> ChangeScenarioAsync(Guid id, SimulationScenario scenario, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) throw new InvalidOperationException("The simulator is disabled.");
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await PersistAsync(async (database, detector) =>
            {
                var machine = await database.Machines.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.IsSimulated, cancellationToken);
                if (machine is null) return false;
                if (scenario != SimulationScenario.Maintenance && await database.MaintenanceRecords.AnyAsync(record => record.MachineId == id && record.Status == MaintenanceStatus.InProgress, cancellationToken))
                    throw new WorkflowException("Complete all in-progress maintenance for this machine before changing its scenario.");
                machine.SimulationScenario = scenario;
                var reading = generator.Generate(machine, scenario, clock.GetUtcNow());
                machine.Status = reading.Status;
                database.TelemetryReadings.Add(reading);
                await detector.DetectAsync(machine, reading, cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                return true;
            });
        }
        finally { gate.Release(); }
    }

    private async Task<T> PersistAsync<T>(Func<PlantOpsDbContext, IAlertDetector, Task<T>> operation)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<PlantOpsDbContext>();
            var detector = scope.ServiceProvider.GetRequiredService<IAlertDetector>();
            try { return await operation(database, detector); }
            // A second local API instance may have created the same open alert or changed the machine.
            // Retry with a fresh context after the failed SaveChanges transaction has rolled back.
            catch (DbUpdateConcurrencyException) when (attempt < 2) { }
            catch (DbUpdateException exception) when (attempt < 2 && exception.InnerException is SqlException { Number: 2601 or 2627 }) { }
        }
    }

}

public sealed class SimulatorWorker(SimulatorService simulator, IOptions<SimulatorOptions> options, ILogger<SimulatorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.IntervalSeconds));
        do
        {
            try { await simulator.GenerateAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Simulated readings could not be saved; the next scheduled tick will retry."); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
