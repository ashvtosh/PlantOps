using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed record ReadingDto(long Id, decimal TemperatureC, decimal PressureBar, decimal SpeedRpm, MachineStatus Status, DateTimeOffset RecordedAtUtc);
public sealed record ThresholdDto(decimal MinTemperatureC, decimal MaxTemperatureC, decimal MinPressureBar, decimal MaxPressureBar, decimal MinSpeedRpm, decimal MaxSpeedRpm);
public sealed record MachineDto(Guid Id, string Code, string Name, string Location, MachineStatus Status, bool IsSimulated, SimulationScenario SimulationScenario,
    string Condition, ThresholdDto Thresholds, ReadingDto? Latest, IReadOnlyList<MetricBreach> Breaches);

public sealed class MachineQueryService(PlantOpsDbContext database, TimeProvider clock)
{
    public async Task<IReadOnlyList<MachineDto>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await database.Machines.AsNoTracking().OrderBy(machine => machine.Code)
            .Select(machine => new
            {
                Machine = machine,
                Latest = database.TelemetryReadings.Where(reading => reading.MachineId == machine.Id)
                    .OrderByDescending(reading => reading.RecordedAtUtc).ThenByDescending(reading => reading.Id).FirstOrDefault()
            }).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return rows.Select(row => new MachineDto(row.Machine.Id, row.Machine.Code, row.Machine.Name, row.Machine.Location, row.Machine.Status,
            row.Machine.IsSimulated, row.Machine.SimulationScenario, TelemetryEvaluator.Condition(row.Machine, row.Latest, now),
            new(row.Machine.MinTemperatureC, row.Machine.MaxTemperatureC, row.Machine.MinPressureBar, row.Machine.MaxPressureBar, row.Machine.MinSpeedRpm, row.Machine.MaxSpeedRpm),
            row.Latest is null ? null : ToDto(row.Latest), row.Latest is null ? [] : TelemetryEvaluator.Evaluate(row.Machine, row.Latest))).ToArray();
    }

    public static ReadingDto ToDto(TelemetryReading reading) => new(reading.Id, reading.TemperatureC, reading.PressureBar, reading.SpeedRpm, reading.Status, reading.RecordedAtUtc);
}
