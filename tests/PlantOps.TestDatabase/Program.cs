using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Security;

var name = Environment.GetEnvironmentVariable("PLANTOPS_TEST_DATABASE_NAME") ?? "";
if (!Regex.IsMatch(name, "^PlantOps_Test_[0-9a-f]{32}$")) throw new InvalidOperationException("Only a uniquely named local test database can be managed.");
var adminPassword = Environment.GetEnvironmentVariable("PLANTOPS_SQL_SA_PASSWORD");
var password = Environment.GetEnvironmentVariable("PLANTOPS_SQL_APP_PASSWORD");
if (string.IsNullOrWhiteSpace(adminPassword)) throw new InvalidOperationException("Local test setup requires local SQL administrator configuration.");
if (string.IsNullOrWhiteSpace(password)) throw new InvalidOperationException("Local test application password is required.");
var admin = new SqlConnectionStringBuilder { DataSource="127.0.0.1,1433", InitialCatalog="master", UserID="sa", Password=adminPassword, Encrypt=true, TrustServerCertificate=true, ConnectTimeout=10 };
await using (var master = new SqlConnection(admin.ConnectionString))
{
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    if (args.Contains("--drop"))
    {
        command.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
        await command.ExecuteNonQueryAsync();
        Console.WriteLine("Isolated local test database removed.");
        return;
    }
    command.CommandText = $"CREATE DATABASE [{name}];";
    await command.ExecuteNonQueryAsync();
    // A hosted CI SQL container starts empty; local development already has this login.
    command.CommandText = """
        IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'plantops_app')
        BEGIN
            DECLARE @sql nvarchar(max) = N'CREATE LOGIN [plantops_app] WITH PASSWORD = ' + QUOTENAME(@Password, '''') + N', CHECK_POLICY = ON;';
            EXEC sys.sp_executesql @sql;
        END;
        """;
    command.Parameters.AddWithValue("@Password",password);
    await command.ExecuteNonQueryAsync();
}
admin.InitialCatalog=name;
await using (var database = new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>().UseSqlServer(admin.ConnectionString).Options))
    await database.Database.MigrateAsync();
await using (var connection = new SqlConnection(admin.ConnectionString))
{
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText="CREATE USER [plantops_app] FOR LOGIN [plantops_app]; CREATE ROLE [plantops_runtime]; GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dbo] TO [plantops_runtime]; ALTER ROLE [plantops_runtime] ADD MEMBER [plantops_app];";
    await command.ExecuteNonQueryAsync();
}
var runtime = new SqlConnectionStringBuilder(admin.ConnectionString) { UserID="plantops_app", Password=password };
var output = Environment.GetEnvironmentVariable("PLANTOPS_TEST_DATABASE_OUTPUT") ?? throw new InvalidOperationException("Private test output folder is required.");
Directory.CreateDirectory(output);
await LocalIdentitySeeder.SeedAsync(runtime.ConnectionString, Directory.GetCurrentDirectory(), output);
await DemoMachineSeeder.SeedAsync(runtime.ConnectionString);
await File.WriteAllTextAsync(Path.Combine(output,"settings.json"),JsonSerializer.Serialize(new { ConnectionStrings=new { PlantOps=runtime.ConnectionString } }));
Console.WriteLine("Isolated local test database initialized; no demo application data was changed.");
