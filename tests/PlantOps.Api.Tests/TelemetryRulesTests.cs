using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using PlantOps.Api.Domain;
using PlantOps.Api.Services;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Unit")]
public sealed class TelemetryRulesTests
{
    private static Machine Machine() => new()
    {
        MinTemperatureC = 20, MaxTemperatureC = 80,
        MinPressureBar = 1, MaxPressureBar = 5,
        MinSpeedRpm = 200, MaxSpeedRpm = 1800
    };

    [TestCase(20, 1, 200)]
    [TestCase(80, 5, 1800)]
    public void OperatingLimitsAreInclusive(decimal temperature, decimal pressure, decimal speed)
    {
        var reading = new TelemetryReading { TemperatureC = temperature, PressureBar = pressure, SpeedRpm = speed, Status = MachineStatus.Running };
        Assert.That(TelemetryEvaluator.Evaluate(Machine(), reading), Is.Empty);
    }

    [TestCase(81, 3, 1000, "Temperature")]
    [TestCase(19, 3, 1000, "Temperature")]
    [TestCase(40, 6, 1000, "Pressure")]
    [TestCase(40, 0, 1000, "Pressure")]
    [TestCase(40, 3, 1900, "Speed")]
    [TestCase(40, 3, 100, "Speed")]
    public void ValuesOutsideLimitsIdentifyTheBreachedMetric(decimal temperature, decimal pressure, decimal speed, string expected)
    {
        var reading = new TelemetryReading { TemperatureC = temperature, PressureBar = pressure, SpeedRpm = speed, Status = MachineStatus.Running };
        Assert.That(TelemetryEvaluator.Evaluate(Machine(), reading).Select(breach => breach.Metric), Is.EqualTo(new[] { expected }));
    }

    [TestCase(MachineStatus.Stopped)]
    [TestCase(MachineStatus.UnderMaintenance)]
    public void StoppedMachinesDoNotReportLowSpeedAsAnOperatingBreach(MachineStatus status)
    {
        var reading = new TelemetryReading { TemperatureC = 30, PressureBar = 0, SpeedRpm = 0, Status = status };
        Assert.That(TelemetryEvaluator.Evaluate(Machine(), reading), Is.Empty);
    }

    [Test]
    public void MissingAndOldDataAreNotPresentedAsHealthy()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.That(TelemetryEvaluator.Condition(Machine(), null, now), Is.EqualTo("NoData"));
        var reading = new TelemetryReading { TemperatureC = 40, PressureBar = 3, SpeedRpm = 1000, Status = MachineStatus.Running, RecordedAtUtc = now.AddSeconds(-31) };
        Assert.That(TelemetryEvaluator.Condition(Machine(), reading, now), Is.EqualTo("Stale"));
    }

    [TestCase(SimulationScenario.Normal, MachineStatus.Running)]
    [TestCase(SimulationScenario.HighTemperature, MachineStatus.Running)]
    [TestCase(SimulationScenario.Stopped, MachineStatus.Stopped)]
    [TestCase(SimulationScenario.Maintenance, MachineStatus.UnderMaintenance)]
    public void SimulatorGeneratesTheIntendedScenario(SimulationScenario scenario, MachineStatus expectedStatus)
    {
        var machine = Machine();
        var timestamp = DateTimeOffset.UtcNow;
        var reading = new ReadingGenerator().Generate(machine, scenario, timestamp);
        Assert.Multiple(() =>
        {
            Assert.That(reading.MachineId, Is.EqualTo(machine.Id));
            Assert.That(reading.RecordedAtUtc, Is.EqualTo(timestamp));
            Assert.That(reading.Status, Is.EqualTo(expectedStatus));
        });
        if (scenario == SimulationScenario.HighTemperature)
            Assert.That(TelemetryEvaluator.Evaluate(machine, reading).Select(breach => breach.Metric), Is.EqualTo(new[] { "Temperature" }));
        else Assert.That(TelemetryEvaluator.Evaluate(machine, reading), Is.Empty);
        if (expectedStatus != MachineStatus.Running) Assert.That(reading.SpeedRpm, Is.Zero);
    }

    [Test]
    public async Task DisabledSimulatorDoesNotAccessDatabaseOrGenerateReadings()
    {
        var scopeFactory = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        var generator = new Mock<IReadingGenerator>(MockBehavior.Strict);
        using var gate = new PlantOperationGate();
        var simulator = new SimulatorService(scopeFactory.Object, generator.Object, TimeProvider.System,
            Options.Create(new SimulatorOptions { Enabled = false }), gate);
        Assert.That(await simulator.GenerateAsync(CancellationToken.None), Is.Zero);
        Assert.ThrowsAsync<InvalidOperationException>(() => simulator.ChangeScenarioAsync(Guid.NewGuid(), SimulationScenario.Normal, CancellationToken.None));
        scopeFactory.VerifyNoOtherCalls();
        generator.VerifyNoOtherCalls();
    }
}
