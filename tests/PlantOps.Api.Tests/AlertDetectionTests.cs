using Moq;
using PlantOps.Api.Domain;
using PlantOps.Api.Services;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Unit")]
public sealed class AlertDetectionTests
{
    private static Machine Machine() => new()
    {
        Name = "Test mixer", MinTemperatureC = 20, MaxTemperatureC = 80,
        MinPressureBar = 1, MaxPressureBar = 5, MinSpeedRpm = 200, MaxSpeedRpm = 1800
    };
    private static TelemetryReading Reading(Machine machine) => new()
    {
        MachineId = machine.Id, TemperatureC = 85, PressureBar = 3, SpeedRpm = 1000,
        Status = MachineStatus.Running, RecordedAtUtc = DateTimeOffset.UtcNow
    };

    [Test]
    public async Task BreachStagesAlertLinkedToItsUnsavedReading()
    {
        var machine = Machine();
        var reading = Reading(machine);
        var repository = new Mock<IAlertRepository>(MockBehavior.Strict);
        repository.Setup(store => store.GetOpenMetricsAsync(machine.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<TelemetryMetric>());
        Alert? staged = null;
        repository.Setup(store => store.Add(It.IsAny<Alert>())).Callback<Alert>(alert => staged = alert);
        var created = await new ThresholdAlertDetector(repository.Object).DetectAsync(machine, reading, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(created, Is.EqualTo(1));
            Assert.That(staged!.SourceReading, Is.SameAs(reading));
            Assert.That(staged.MachineId, Is.EqualTo(machine.Id));
            Assert.That(staged.ObservedValue, Is.EqualTo(85));
            Assert.That(staged.ThresholdValue, Is.EqualTo(80));
            Assert.That(staged.RaisedAtUtc, Is.EqualTo(reading.RecordedAtUtc));
            Assert.That(staged.Status, Is.EqualTo(AlertStatus.Active));
        });
        repository.Verify(store => store.Add(It.IsAny<Alert>()), Times.Once);
    }

    [Test]
    public async Task ExistingOpenMetricDoesNotCreateAnotherAlert()
    {
        var machine = Machine();
        var repository = new Mock<IAlertRepository>(MockBehavior.Strict);
        repository.Setup(store => store.GetOpenMetricsAsync(machine.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<TelemetryMetric> { TelemetryMetric.Temperature });
        Assert.That(await new ThresholdAlertDetector(repository.Object).DetectAsync(machine, Reading(machine), CancellationToken.None), Is.Zero);
        repository.Verify(store => store.Add(It.IsAny<Alert>()), Times.Never);
    }

    [Test]
    public async Task MultipleBreachedMetricsProduceSeparateAlerts()
    {
        var machine = Machine();
        var reading = Reading(machine);
        reading.PressureBar = 7;
        reading.SpeedRpm = 1900;
        var repository = new Mock<IAlertRepository>();
        repository.Setup(store => store.GetOpenMetricsAsync(machine.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<TelemetryMetric>());
        Assert.That(await new ThresholdAlertDetector(repository.Object).DetectAsync(machine, reading, CancellationToken.None), Is.EqualTo(3));
        repository.Verify(store => store.Add(It.IsAny<Alert>()), Times.Exactly(3));
    }

    [TestCase(MachineStatus.Stopped)]
    [TestCase(MachineStatus.UnderMaintenance)]
    public async Task NonOperatingReadingsDoNotCreateAlertsOrQueryRepository(MachineStatus status)
    {
        var machine = Machine();
        var reading = Reading(machine);
        reading.Status = status;
        var repository = new Mock<IAlertRepository>(MockBehavior.Strict);
        Assert.That(await new ThresholdAlertDetector(repository.Object).DetectAsync(machine, reading, CancellationToken.None), Is.Zero);
        repository.VerifyNoOtherCalls();
    }

    [Test]
    public async Task NormalReadingsDoNotQueryRepository()
    {
        var machine = Machine();
        var reading = Reading(machine);
        reading.TemperatureC = 80;
        var repository = new Mock<IAlertRepository>(MockBehavior.Strict);
        Assert.That(await new ThresholdAlertDetector(repository.Object).DetectAsync(machine, reading, CancellationToken.None), Is.Zero);
        repository.VerifyNoOtherCalls();
    }

    [TestCase(85, 80, AlertSeverity.Warning)]
    [TestCase(86, 80, AlertSeverity.Critical)]
    [TestCase(18, 20, AlertSeverity.Warning)]
    [TestCase(14, 20, AlertSeverity.Critical)]
    public void SeverityUsesDeviationFromTheBreachedBoundary(decimal value, decimal expectedThreshold, AlertSeverity severity)
    {
        var machine = Machine();
        var reading = Reading(machine);
        reading.TemperatureC = value;
        var alert = AlertCandidateFactory.Create(machine, reading, new MetricBreach("Temperature", value, 20, 80));
        Assert.That(alert.ThresholdValue, Is.EqualTo(expectedThreshold));
        Assert.That(alert.Severity, Is.EqualTo(severity));
    }
}
