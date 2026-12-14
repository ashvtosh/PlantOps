using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Security;

namespace PlantOps.Api.Data;

// Explicit operator-only command. This is never run by the web host on startup.
public static class AzureDatabaseInitializer
{
    public const string ApprovedServer = "plantops-sql-ashutosh-1128.database.windows.net";

    public static async Task InitializeAsync(string contentRoot)
    {
        if (Environment.GetEnvironmentVariable("PLANTOPS_AZURE_SETUP") != "true")
            throw new InvalidOperationException("Azure setup requires explicit operator configuration.");
        var principalText = Environment.GetEnvironmentVariable("PLANTOPS_AZURE_APP_PRINCIPAL_ID");
        if (!Guid.TryParse(principalText, out var principal))
            throw new InvalidOperationException("The approved web app managed identity object ID is required.");
        if (!Guid.TryParse(Environment.GetEnvironmentVariable("PLANTOPS_AZURE_APP_CLIENT_ID"), out var clientId))
            throw new InvalidOperationException("The approved web app managed identity client ID is required.");
        var tokenFile = Environment.GetEnvironmentVariable("PLANTOPS_AZURE_SQL_TOKEN_FILE");
        var outputFolder = Environment.GetEnvironmentVariable("PLANTOPS_AZURE_PRIVATE_OUTPUT");
        if (string.IsNullOrWhiteSpace(tokenFile) || string.IsNullOrWhiteSpace(outputFolder))
            throw new InvalidOperationException("Private token and credential output paths are required.");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "tcp:" + ApprovedServer + ",1433", InitialCatalog = "PlantOps",
            Encrypt = true, TrustServerCertificate = false, ConnectTimeout = 30,
            ApplicationName = "PlantOps.AzureSchemaSetup"
        }.ConnectionString;
        await using var connection = new SqlConnection(connectionString)
        {
            AccessToken = (await File.ReadAllTextAsync(tokenFile)).Trim()
        };
        await connection.OpenAsync();
        await using (var database = new PlantOpsDbContext(new DbContextOptionsBuilder<PlantOpsDbContext>().UseSqlServer(connection).Options))
        {
            await database.Database.MigrateAsync();
        }
        // Entra service principals use the client/application ID as their SQL SID.
        // Direct mapping avoids granting the SQL server Microsoft Graph directory-read permissions.
        var sid = "0x" + Convert.ToHexString(clientId.ToByteArray());
        var oldObjectSid = "0x" + Convert.ToHexString(principal.ToByteArray());
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                IF EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_cloud_app' AND sid NOT IN ({sid}, {oldObjectSid}))
                    THROW 51000, 'Existing cloud runtime user belongs to another identity.', 1;
                -- Repair only the known object-ID mapping created by the initial demo setup.
                IF {sid} <> {oldObjectSid} AND EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_cloud_app' AND sid = {oldObjectSid})
                    DROP USER [plantops_cloud_app];
                IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_cloud_app')
                    CREATE USER [plantops_cloud_app] WITH SID = {sid}, TYPE = E;
                IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'plantops_runtime')
                    CREATE ROLE [plantops_runtime];
                GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[dbo] TO [plantops_runtime];
                IF NOT EXISTS (
                    SELECT 1 FROM sys.database_role_members m
                    JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                    JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
                    WHERE r.name = N'plantops_runtime' AND u.name = N'plantops_cloud_app')
                    ALTER ROLE [plantops_runtime] ADD MEMBER [plantops_cloud_app];
                SELECT sid FROM sys.database_principals WHERE name = N'plantops_cloud_app';
                """;
            var actualSid = (byte[])(await command.ExecuteScalarAsync())!;
            if (!actualSid.SequenceEqual(clientId.ToByteArray()))
                throw new InvalidOperationException("Existing cloud runtime user belongs to another identity; no identity replacement was performed.");
        }
        await LocalIdentitySeeder.SeedAsync(connectionString, contentRoot, outputFolder, connection);
        await DemoMachineSeeder.SeedAsync(connectionString, connection);
        Console.WriteLine("Azure schema, restricted managed identity user and demo data initialized. Credentials saved privately.");
    }
}
