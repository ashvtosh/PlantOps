using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Security;

namespace PlantOps.Api.Data;

public static class LocalDatabaseInitializer
{
    public static async Task InitializeAsync(string contentRoot, bool compose = false)
    {
        var adminPassword = Environment.GetEnvironmentVariable("PLANTOPS_SQL_SA_PASSWORD");
        var appPassword = Environment.GetEnvironmentVariable("PLANTOPS_SQL_APP_PASSWORD");
        if (string.IsNullOrWhiteSpace(adminPassword) || string.IsNullOrWhiteSpace(appPassword))
        {
            throw new InvalidOperationException("Run scripts/initialize-persistence.ps1 to provide local setup credentials.");
        }

        // Targets are fixed to the local host or the explicitly enabled Compose SQL service.
        var adminConnection = new SqlConnectionStringBuilder
        {
            DataSource = compose ? "sqlserver,1433" : "127.0.0.1,1433",
            InitialCatalog = "master",
            UserID = "sa",
            Password = adminPassword,
            Encrypt = true,
            TrustServerCertificate = true,
            ConnectTimeout = 10,
            ApplicationName = "PlantOps.LocalSchemaSetup"
        };

        await using (var connection = new SqlConnection(adminConnection.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "IF DB_ID(N'PlantOps') IS NULL CREATE DATABASE [PlantOps];";
            await command.ExecuteNonQueryAsync();
        }
        adminConnection.InitialCatalog = "PlantOps";

        Console.WriteLine("Applying migrations to the local PlantOps database...");
        await using (var database = new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>()
            .UseSqlServer(adminConnection.ConnectionString).Options))
        {
            await database.Database.MigrateAsync();
        }

        Console.WriteLine("Configuring the application login with data access only...");
        await using (var connection = new SqlConnection(adminConnection.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'plantops_app')
                BEGIN
                    DECLARE @loginSql nvarchar(max) =
                        N'CREATE LOGIN [plantops_app] WITH PASSWORD = '
                        + QUOTENAME(@AppPassword, '''')
                        + N', CHECK_POLICY = ON, DEFAULT_DATABASE = [PlantOps];';
                    EXEC sys.sp_executesql @loginSql;
                END;
                IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_app')
                    CREATE USER [plantops_app] FOR LOGIN [plantops_app];
                IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_runtime')
                    CREATE ROLE [plantops_runtime];
                GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dbo] TO [plantops_runtime];
                IF NOT EXISTS (
                    SELECT 1 FROM sys.database_role_members members
                    JOIN sys.database_principals roles ON roles.principal_id = members.role_principal_id
                    JOIN sys.database_principals users ON users.principal_id = members.member_principal_id
                    WHERE roles.name = N'plantops_runtime' AND users.name = N'plantops_app')
                    ALTER ROLE [plantops_runtime] ADD MEMBER [plantops_app];
                """;
            command.Parameters.Add(new SqlParameter("@AppPassword", System.Data.SqlDbType.NVarChar, 128) { Value = appPassword });
            await command.ExecuteNonQueryAsync();
        }

        var appConnection = new SqlConnectionStringBuilder(adminConnection.ConnectionString)
        {
            UserID = "plantops_app",
            Password = appPassword,
            ApplicationName = "PlantOps.Api"
        };
        await using (var database = new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>()
            .UseSqlServer(appConnection.ConnectionString).Options))
        {
            await database.Machines.AsNoTracking().AnyAsync();
            await database.TelemetryReadings.AsNoTracking().AnyAsync();
            await database.Alerts.AsNoTracking().AnyAsync();
            await database.MaintenanceRecords.AsNoTracking().AnyAsync();
            await LocalPersistenceVerifier.VerifyAsync(database);
        }
        await using (var connection = new SqlConnection(appConnection.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE')";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 0)
            {
                throw new InvalidOperationException("Application login unexpectedly has schema creation permission.");
            }
        }

        var settingsPath = Path.Combine(contentRoot, "appsettings.Local.json");
        await LocalIdentitySeeder.SeedAsync(appConnection.ConnectionString, contentRoot, compose ? "/bootstrap-output" : null);
        await DemoMachineSeeder.SeedAsync(appConnection.ConnectionString);
        if (compose)
        {
            Console.WriteLine("Compose database setup complete. Runtime configuration is supplied separately through environment variables.");
            return;
        }
        var settings = File.Exists(settingsPath)
            ? JsonNode.Parse(await File.ReadAllTextAsync(settingsPath))!.AsObject()
            : new JsonObject();
        var connectionStrings = settings["ConnectionStrings"] as JsonObject ?? new JsonObject();
        connectionStrings["PlantOps"] = appConnection.ConnectionString;
        if (settings["ConnectionStrings"] is null) settings["ConnectionStrings"] = connectionStrings;
        await File.WriteAllTextAsync(settingsPath, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine("Verified all four application tables using the restricted application login.");
        Console.WriteLine("Verified related inserts, duplicate-alert prevention, and reopening after closure; all test records rolled back.");
        Console.WriteLine("Saved the API connection in ignored appsettings.Local.json. No password printed.");
        Console.WriteLine("Persistence setup complete. Restart the API and check /health/ready.");
    }
}
