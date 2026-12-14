using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PlantOps.Api.Data;

namespace PlantOps.Api.Health;

public sealed class DatabaseReadinessCheck(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<PlantOpsDbContext>();
            // Query all application tables to detect both connection and schema/permission failures.
            await database.Machines.AsNoTracking().AnyAsync(cancellationToken);
            await database.TelemetryReadings.AsNoTracking().AnyAsync(cancellationToken);
            await database.Alerts.AsNoTracking().AnyAsync(cancellationToken);
            await database.MaintenanceRecords.AsNoTracking().AnyAsync(cancellationToken);
            await database.Users.AsNoTracking().AnyAsync(cancellationToken);
            await database.Roles.AsNoTracking().AnyAsync(cancellationToken);
            await database.AlertNotifications.AsNoTracking().AnyAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Do not expose connection details through a public health endpoint.
            return HealthCheckResult.Unhealthy("Database is unavailable or its schema is not ready.");
        }
    }
}
