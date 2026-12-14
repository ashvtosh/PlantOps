using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using PlantOps.Api.Domain;
using PlantOps.Api.Services;

namespace PlantOps.Api.Data;

public static class DemoMachineSeeder
{
    public static async Task SeedAsync(string connectionString, SqlConnection? setupConnection = null)
    {
        var options = new DbContextOptionsBuilder<PlantOpsDbContext>();
        if (setupConnection is null) options.UseSqlServer(connectionString);
        else options.UseSqlServer(setupConnection);
        await using var database = new PlantOpsDbContext(options.Options);
        var definitions = new[]
        {
            ("MX-001", "High-shear mixer", "Granulation / Line 1", SimulationScenario.Normal, 65m, 1400m),
            ("TP-002", "Tablet press", "Compression / Line 1", SimulationScenario.HighTemperature, 80m, 1800m),
            ("CT-003", "Coating drum", "Coating / Line 2", SimulationScenario.Normal, 75m, 800m),
            ("PK-004", "Blister packaging", "Packaging / Line 2", SimulationScenario.Stopped, 60m, 1200m),
            ("FB-005", "Fluid bed dryer", "Drying / Line 1", SimulationScenario.Maintenance, 90m, 1500m)
        };
        var generator = new ReadingGenerator();
        foreach (var (code, name, location, scenario, maxTemperature, maxSpeed) in definitions)
        {
            if (await database.Machines.AnyAsync(machine => machine.Code == code)) continue;
            var machine = new Machine
            {
                Code = code, Name = name, Location = location, IsSimulated = true, SimulationScenario = scenario,
                MinTemperatureC = 20, MaxTemperatureC = maxTemperature, MinPressureBar = 0, MaxPressureBar = 5,
                MinSpeedRpm = 200, MaxSpeedRpm = maxSpeed
            };
            var now = DateTimeOffset.UtcNow;
            database.Machines.Add(machine);
            for (var index = 29; index >= 0; index--)
            {
                var historicalScenario = scenario == SimulationScenario.HighTemperature && index > 5 ? SimulationScenario.Normal : scenario;
                var reading = generator.Generate(machine, historicalScenario, now.AddSeconds(-index * 5));
                machine.Status = reading.Status;
                database.TelemetryReadings.Add(reading);
            }
        }
        await database.SaveChangesAsync();
        Console.WriteLine("Five simulated demo machines are available. Existing machine scenarios and history were preserved.");
    }
}
