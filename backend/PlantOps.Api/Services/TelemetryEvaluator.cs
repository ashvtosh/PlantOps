using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed record MetricBreach(string Metric, decimal Value, decimal Minimum, decimal Maximum);

public static class TelemetryEvaluator
{
    public static IReadOnlyList<MetricBreach> Evaluate(Machine machine, TelemetryReading reading)
    {
        if (reading.Status != MachineStatus.Running) return [];
        var breaches = new List<MetricBreach>();
        void Check(string metric, decimal value, decimal minimum, decimal maximum)
        {
            if (value < minimum || value > maximum) breaches.Add(new(metric, value, minimum, maximum));
        }
        Check("Temperature", reading.TemperatureC, machine.MinTemperatureC, machine.MaxTemperatureC);
        Check("Pressure", reading.PressureBar, machine.MinPressureBar, machine.MaxPressureBar);
        Check("Speed", reading.SpeedRpm, machine.MinSpeedRpm, machine.MaxSpeedRpm);
        return breaches;
    }

    public static string Condition(Machine machine, TelemetryReading? reading, DateTimeOffset now)
    {
        if (reading is null) return "NoData";
        if (now - reading.RecordedAtUtc > TimeSpan.FromSeconds(30)) return "Stale";
        if (reading.Status == MachineStatus.UnderMaintenance) return "Maintenance";
        if (reading.Status == MachineStatus.Stopped) return "Stopped";
        return Evaluate(machine, reading).Count > 0 ? "Attention" : "Normal";
    }
}
