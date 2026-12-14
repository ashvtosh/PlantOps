using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public interface IReadingGenerator
{
    TelemetryReading Generate(Machine machine, SimulationScenario scenario, DateTimeOffset timestamp);
}

public sealed class ReadingGenerator : IReadingGenerator
{
    public TelemetryReading Generate(Machine machine, SimulationScenario scenario, DateTimeOffset timestamp)
    {
        if (scenario == SimulationScenario.None) throw new ArgumentException("A simulation scenario is required.", nameof(scenario));
        decimal InRange(decimal minimum, decimal maximum) => decimal.Round(minimum + (maximum - minimum) * (0.35m + (decimal)Random.Shared.NextDouble() * 0.3m), 3);
        var stopped = scenario is SimulationScenario.Stopped or SimulationScenario.Maintenance;
        return new TelemetryReading
        {
            MachineId = machine.Id,
            TemperatureC = scenario == SimulationScenario.HighTemperature
                ? machine.MaxTemperatureC + decimal.Round(2m + (decimal)Random.Shared.NextDouble() * 6m, 3)
                : InRange(machine.MinTemperatureC, machine.MaxTemperatureC),
            PressureBar = stopped ? 0 : InRange(machine.MinPressureBar, machine.MaxPressureBar),
            SpeedRpm = stopped ? 0 : InRange(machine.MinSpeedRpm, machine.MaxSpeedRpm),
            Status = scenario == SimulationScenario.Maintenance ? MachineStatus.UnderMaintenance
                : scenario == SimulationScenario.Stopped ? MachineStatus.Stopped : MachineStatus.Running,
            RecordedAtUtc = timestamp, ReceivedAtUtc = timestamp
        };
    }
}
