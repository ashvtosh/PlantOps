using PlantOps.Api.Domain;
using PlantOps.Api.Services;

namespace PlantOps.Api.Tests;

[TestFixture, Category("Unit")]
public sealed class WorkflowRulesTests
{
    private static Machine Machine() => new()
    {
        Status = MachineStatus.Running, MinTemperatureC = 20, MaxTemperatureC = 80,
        MinPressureBar = 0, MaxPressureBar = 5, MinSpeedRpm = 200, MaxSpeedRpm = 1800
    };
    private static TelemetryReading Reading(DateTimeOffset now) => new()
    {
        TemperatureC = 40, PressureBar = 2, SpeedRpm = 1000, Status = MachineStatus.Running, RecordedAtUtc = now
    };

    [TestCase(MaintenanceStatus.Open, true, false)]
    [TestCase(MaintenanceStatus.InProgress, false, true)]
    [TestCase(MaintenanceStatus.Completed, false, false)]
    public void WorkTransitionsCannotSkipOrReopenStages(MaintenanceStatus status, bool canStart, bool canComplete)
    {
        Assert.That(MaintenanceRules.CanStart(status), Is.EqualTo(canStart));
        Assert.That(MaintenanceRules.CanComplete(status), Is.EqualTo(canComplete));
    }

    [Test]
    public void AcknowledgedRecoveredAlertCanCloseWithoutMaintenanceWhenNoWorkIsPending()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, Machine(), Reading(now), false, now), Is.Null);
    }

    [Test]
    public void UnacknowledgedAlertCannotCloseEvenWithNormalReadings()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Active }, Machine(), Reading(now), false, now), Does.Contain("Acknowledge"));
    }

    [Test]
    public void IncompleteLinkedWorkBlocksClosure()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, Machine(), Reading(now), true, now), Does.Contain("maintenance"));
    }

    [TestCase(30, true)]
    [TestCase(31, false)]
    [TestCase(-5, true)]
    [TestCase(-6, false)]
    public void ClosureRequiresRecentPlausibleReadingTimestamp(int ageSeconds, bool allowed)
    {
        var now = DateTimeOffset.UtcNow;
        var reading = Reading(now.AddSeconds(-ageSeconds));
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, Machine(), reading, false, now) is null, Is.EqualTo(allowed));
    }

    [Test]
    public void MissingReadingBlocksClosure()
    {
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, Machine(), null, false, DateTimeOffset.UtcNow), Does.Contain("recent"));
    }

    [TestCase(MachineStatus.Stopped)]
    [TestCase(MachineStatus.UnderMaintenance)]
    public void NonOperatingMachineCannotBeClosedAsRecovered(MachineStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        var machine = Machine();
        machine.Status = status;
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, machine, Reading(now), false, now), Does.Contain("normal running"));
    }

    [TestCase(90, 2, 1000)]
    [TestCase(40, 6, 1000)]
    [TestCase(40, 2, 1900)]
    public void AnyOperatingBreachBlocksClosure(decimal temperature, decimal pressure, decimal speed)
    {
        var now = DateTimeOffset.UtcNow;
        var reading = Reading(now);
        reading.TemperatureC = temperature; reading.PressureBar = pressure; reading.SpeedRpm = speed;
        Assert.That(AlertClosureRules.Validate(new Alert { Status = AlertStatus.Acknowledged }, Machine(), reading, false, now), Does.Contain("normal running"));
    }

    [TestCase("  a  ")]
    [TestCase("     ")]
    public void WorkflowNotesCannotSatisfyMinimumLengthWithWhitespace(string notes)
    {
        Assert.Throws<WorkflowException>(() => WorkflowText.Require(notes, 5, 2000, "Notes"));
    }

    [Test]
    public void WorkflowTextPreservesContentAfterTrimming()
    {
        Assert.That(WorkflowText.Require("  Replaced cooling fan.  ", 5, 2000, "Notes"), Is.EqualTo("Replaced cooling fan."));
    }
}
