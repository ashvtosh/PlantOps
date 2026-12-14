using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Domain;
using PlantOps.Api.Security;

namespace PlantOps.Api.Data;

public static class LocalPersistenceVerifier
{
    // Exercises actual SQL relationships and uniqueness using the runtime login.
    // All inserted records are rolled back, including when a check fails.
    public static async Task VerifyAsync(PlantOpsDbContext database)
    {
        await using var transaction = await database.Database.BeginTransactionAsync();
        try
        {
            var auditUser = new ApplicationUser { UserName = "verification-" + Guid.NewGuid(), DisplayName = "Temporary verification" };
            database.Users.Add(auditUser);
            var machine = new Machine
            {
                Code = "VERIFY-" + Guid.NewGuid().ToString("N")[..12],
                Name = "Temporary persistence verification",
                Location = "Local verification",
                MinTemperatureC = 10, MaxTemperatureC = 80,
                MinPressureBar = 0, MaxPressureBar = 5,
                MinSpeedRpm = 0, MaxSpeedRpm = 1500
            };
            database.Machines.Add(machine);
            await database.SaveChangesAsync();

            var reading = new TelemetryReading
            {
                MachineId = machine.Id, RecordedAtUtc = DateTimeOffset.UtcNow,
                TemperatureC = 85, PressureBar = 2, SpeedRpm = 1000,
                Status = MachineStatus.Running
            };
            database.TelemetryReadings.Add(reading);
            await database.SaveChangesAsync();

            Alert CreateAlert() => new()
            {
                MachineId = machine.Id, TelemetryReadingId = reading.Id,
                Metric = TelemetryMetric.Temperature, Severity = AlertSeverity.Warning,
                ObservedValue = 85, ThresholdValue = 80, Message = "Temporary verification alert"
            };
            var alert = CreateAlert();
            database.Alerts.Add(alert);
            await database.SaveChangesAsync();
            var maintenance = new MaintenanceRecord
            {
                MachineId = machine.Id, AlertId = alert.Id, Title = "Temporary verification work",
                Description = "This record will be rolled back.", CreatedByUserId = auditUser.Id
            };
            database.MaintenanceRecords.Add(maintenance);
            await database.SaveChangesAsync();
            if (!await database.MaintenanceRecords.AsNoTracking().AnyAsync(record => record.Id == maintenance.Id))
                throw new InvalidOperationException("Could not read back the related maintenance record.");

            database.Alerts.Add(CreateAlert());
            var duplicateRejected = false;
            try { await database.SaveChangesAsync(); }
            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                duplicateRejected = true;
                database.ChangeTracker.Clear();
            }
            if (!duplicateRejected)
                throw new InvalidOperationException("Duplicate open alerts were not rejected by SQL Server.");

            // After closing the first alert, a new breach for that metric is permitted.
            var storedAlert = await database.Alerts.SingleAsync(candidate => candidate.Id == alert.Id);
            storedAlert.Status = AlertStatus.Closed;
            storedAlert.ClosedAtUtc = DateTimeOffset.UtcNow;
            storedAlert.ClosedByUserId = auditUser.Id;
            await database.SaveChangesAsync();
            database.Alerts.Add(CreateAlert());
            await database.SaveChangesAsync();
        }
        finally
        {
            await transaction.RollbackAsync();
            database.ChangeTracker.Clear();
        }
    }
}
