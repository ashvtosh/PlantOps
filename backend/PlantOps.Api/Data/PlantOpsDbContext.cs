using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using PlantOps.Api.Domain;
using PlantOps.Api.Security;

namespace PlantOps.Api.Data;

public sealed class PlantOpsDbContext(DbContextOptions<PlantOpsDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<TelemetryReading> TelemetryReadings => Set<TelemetryReading>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<MaintenanceRecord> MaintenanceRecords => Set<MaintenanceRecord>();
    public DbSet<AlertNotification> AlertNotifications => Set<AlertNotification>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(12, 3);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<ApplicationUser>().Property(user => user.DisplayName).HasMaxLength(120).IsRequired();
        var machines = modelBuilder.Entity<Machine>();
        machines.ToTable("Machines", table =>
        {
            table.HasCheckConstraint("CK_Machines_TemperatureRange", "[MinTemperatureC] < [MaxTemperatureC]");
            table.HasCheckConstraint("CK_Machines_PressureRange", "[MinPressureBar] >= 0 AND [MinPressureBar] < [MaxPressureBar]");
            table.HasCheckConstraint("CK_Machines_SpeedRange", "[MinSpeedRpm] >= 0 AND [MinSpeedRpm] < [MaxSpeedRpm]");
        });
        machines.HasKey(machine => machine.Id);
        machines.Property(machine => machine.Code).HasMaxLength(40).IsRequired();
        machines.HasIndex(machine => machine.Code).IsUnique();
        machines.Property(machine => machine.Name).HasMaxLength(120).IsRequired();
        machines.Property(machine => machine.Location).HasMaxLength(120).IsRequired();
        machines.Property(machine => machine.Status).HasConversion<string>().HasMaxLength(24);
        machines.Property(machine => machine.SimulationScenario).HasConversion<string>().HasMaxLength(24);
        machines.Property(machine => machine.RowVersion).IsRowVersion();

        var readings = modelBuilder.Entity<TelemetryReading>();
        readings.ToTable("TelemetryReadings");
        readings.HasKey(reading => reading.Id);
        readings.Property(reading => reading.Status).HasConversion<string>().HasMaxLength(24);
        readings.HasIndex(reading => new { reading.MachineId, reading.RecordedAtUtc });
        readings.HasOne<Machine>().WithMany().HasForeignKey(reading => reading.MachineId).OnDelete(DeleteBehavior.Restrict);

        var alerts = modelBuilder.Entity<Alert>();
        alerts.ToTable("Alerts", table =>
            table.HasCheckConstraint("CK_Alerts_ClosedState", "([Status] = 'Closed' AND [ClosedAtUtc] IS NOT NULL) OR ([Status] <> 'Closed' AND [ClosedAtUtc] IS NULL)"));
        alerts.HasKey(alert => alert.Id);
        alerts.Property(alert => alert.Metric).HasConversion<string>().HasMaxLength(24);
        alerts.Property(alert => alert.Severity).HasConversion<string>().HasMaxLength(24);
        alerts.Property(alert => alert.Status).HasConversion<string>().HasMaxLength(24);
        alerts.Property(alert => alert.Message).HasMaxLength(500).IsRequired();
        alerts.Property(alert => alert.AcknowledgedByUserId).HasMaxLength(450);
        alerts.Property(alert => alert.ClosedByUserId).HasMaxLength(450);
        alerts.Property(alert => alert.ClosureNotes).HasMaxLength(2000);
        alerts.Property(alert => alert.RowVersion).IsRowVersion();
        // An acknowledged alert remains open until explicitly closed.
        alerts.HasIndex(alert => new { alert.MachineId, alert.Metric })
            .IsUnique().HasFilter("[ClosedAtUtc] IS NULL");
        alerts.HasIndex(alert => new { alert.Status, alert.RaisedAtUtc });
        alerts.HasOne(alert => alert.Machine).WithMany().HasForeignKey(alert => alert.MachineId).OnDelete(DeleteBehavior.Restrict);
        alerts.HasOne(alert => alert.SourceReading).WithMany().HasForeignKey(alert => alert.TelemetryReadingId).OnDelete(DeleteBehavior.Restrict);
        alerts.HasOne<ApplicationUser>().WithMany().HasForeignKey(alert => alert.AcknowledgedByUserId).OnDelete(DeleteBehavior.Restrict);
        alerts.HasOne<ApplicationUser>().WithMany().HasForeignKey(alert => alert.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);

        var maintenance = modelBuilder.Entity<MaintenanceRecord>();
        maintenance.ToTable("MaintenanceRecords", table =>
            table.HasCheckConstraint("CK_MaintenanceRecords_CompletedState", "([Status] = 'Completed' AND [CompletedAtUtc] IS NOT NULL) OR ([Status] <> 'Completed' AND [CompletedAtUtc] IS NULL)"));
        maintenance.HasKey(record => record.Id);
        maintenance.Property(record => record.Title).HasMaxLength(160).IsRequired();
        maintenance.Property(record => record.Description).HasMaxLength(2000).IsRequired();
        maintenance.Property(record => record.CompletionNotes).HasMaxLength(2000);
        maintenance.Property(record => record.CreatedByUserId).HasMaxLength(450).IsRequired();
        maintenance.Property(record => record.StartedByUserId).HasMaxLength(450);
        maintenance.Property(record => record.CompletedByUserId).HasMaxLength(450);
        maintenance.Property(record => record.Status).HasConversion<string>().HasMaxLength(24);
        maintenance.Property(record => record.RowVersion).IsRowVersion();
        maintenance.HasIndex(record => new { record.MachineId, record.Status });
        maintenance.HasOne<Machine>().WithMany().HasForeignKey(record => record.MachineId).OnDelete(DeleteBehavior.Restrict);
        maintenance.HasOne<Alert>().WithMany().HasForeignKey(record => record.AlertId).OnDelete(DeleteBehavior.Restrict);
        maintenance.HasOne<ApplicationUser>().WithMany().HasForeignKey(record => record.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        maintenance.HasOne<ApplicationUser>().WithMany().HasForeignKey(record => record.StartedByUserId).OnDelete(DeleteBehavior.Restrict);
        maintenance.HasOne<ApplicationUser>().WithMany().HasForeignKey(record => record.CompletedByUserId).OnDelete(DeleteBehavior.Restrict);

        var notifications = modelBuilder.Entity<AlertNotification>();
        notifications.ToTable("AlertNotifications");
        notifications.HasKey(notification => notification.Id);
        notifications.HasIndex(notification => notification.AlertId).IsUnique();
        notifications.HasIndex(notification => new { notification.State, notification.NextAttemptAtUtc });
        notifications.Property(notification => notification.State).HasConversion<string>().HasMaxLength(24);
        notifications.Property(notification => notification.PayloadJson).HasMaxLength(16000).IsRequired();
        notifications.Property(notification => notification.LastError).HasMaxLength(256);
        notifications.Property(notification => notification.RowVersion).IsRowVersion();
        notifications.HasOne(notification => notification.Alert).WithMany().HasForeignKey(notification => notification.AlertId).OnDelete(DeleteBehavior.Cascade);
    }
}
