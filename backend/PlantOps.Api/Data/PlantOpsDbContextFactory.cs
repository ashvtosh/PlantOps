using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PlantOps.Api.Data;

// Generating migration files does not require a password or a live database.
public sealed class PlantOpsDbContextFactory : IDesignTimeDbContextFactory<PlantOpsDbContext>
{
    public PlantOpsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__PlantOps")
            ?? "Server=127.0.0.1,1433;Database=PlantOps;Integrated Security=True;Encrypt=True;TrustServerCertificate=True";
        return new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>()
            .UseSqlServer(connectionString).Options);
    }
}
