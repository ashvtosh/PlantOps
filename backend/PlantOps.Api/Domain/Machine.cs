namespace PlantOps.Api.Domain;

public enum MachineStatus { Running, Stopped, UnderMaintenance }
public enum SimulationScenario { None, Normal, HighTemperature, Stopped, Maintenance }

public sealed class Machine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public MachineStatus Status { get; set; } = MachineStatus.Stopped;
    public bool IsSimulated { get; set; }
    public SimulationScenario SimulationScenario { get; set; }
    public decimal MinTemperatureC { get; set; }
    public decimal MaxTemperatureC { get; set; }
    public decimal MinPressureBar { get; set; }
    public decimal MaxPressureBar { get; set; }
    public decimal MinSpeedRpm { get; set; }
    public decimal MaxSpeedRpm { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public byte[] RowVersion { get; set; } = [];
}
