using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using PlantOps.Api.Data;

namespace PlantOps.Api.Security;

public static class LocalIdentitySeeder
{
    public static async Task SeedAsync(string connectionString, string contentRoot, string? privateOutputDirectory = null, SqlConnection? setupConnection = null)
    {
        var operatorPassword = Environment.GetEnvironmentVariable("PLANTOPS_OPERATOR_PASSWORD");
        var supervisorPassword = Environment.GetEnvironmentVariable("PLANTOPS_SUPERVISOR_PASSWORD");
        if (string.IsNullOrWhiteSpace(operatorPassword) || string.IsNullOrWhiteSpace(supervisorPassword))
            throw new InvalidOperationException("Run scripts/initialize-persistence.ps1 to provide the local demo account passwords.");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<PlantOpsDbContext>(options =>
        {
            if (setupConnection is null) options.UseSqlServer(connectionString);
            else options.UseSqlServer(setupConnection);
        });
        services.AddIdentityCore<ApplicationUser>(IdentityConfiguration.Configure)
            .AddRoles<IdentityRole>().AddEntityFrameworkStores<PlantOpsDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { AppRoles.Operator, AppRoles.Supervisor })
        {
            if (!await roles.RoleExistsAsync(role)) Ensure(await roles.CreateAsync(new IdentityRole(role)));
        }

        var accounts = new[]
        {
            new DemoAccount("operator@plantops.local", operatorPassword, AppRoles.Operator, "Plant Operator"),
            new DemoAccount("supervisor@plantops.local", supervisorPassword, AppRoles.Supervisor, "Plant Supervisor")
        };
        foreach (var account in accounts)
        {
            var user = await users.FindByEmailAsync(account.Email);
            if (user is null)
            {
                user = new ApplicationUser { UserName = account.Email, Email = account.Email, DisplayName = account.DisplayName };
                Ensure(await users.CreateAsync(user, account.Password));
            }
            else if (!await users.CheckPasswordAsync(user, account.Password))
            {
                throw new InvalidOperationException("An existing demo account password differs from the local secret. Restore its original value or perform a deliberate password reset.");
            }
            if (await users.IsLockedOutAsync(user))
            {
                Console.WriteLine(account.Role + " demo account is temporarily locked.");
                if (Environment.GetEnvironmentVariable("PLANTOPS_RESET_DEMO_LOCKOUT") == "true")
                {
                    Ensure(await users.SetLockoutEndDateAsync(user, null));
                    Ensure(await users.ResetAccessFailedCountAsync(user));
                    Console.WriteLine(account.Role + " demo lockout reset by explicit local repair.");
                }
            }
            var assignedRoles = await users.GetRolesAsync(user);
            if (assignedRoles.Count == 0) Ensure(await users.AddToRoleAsync(user, account.Role));
            else if (assignedRoles.Count != 1 || assignedRoles[0] != account.Role)
                throw new InvalidOperationException("An existing demo account has unexpected roles. Review its role assignments.");
        }

        var privateFolder = privateOutputDirectory ?? Path.GetFullPath(Path.Combine(contentRoot, "..", "..", ".local"));
        Directory.CreateDirectory(privateFolder);
        await File.WriteAllTextAsync(Path.Combine(privateFolder, "demo-accounts.json"),
            JsonSerializer.Serialize(accounts, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        await File.WriteAllTextAsync(Path.Combine(privateFolder, "demo-accounts.txt"),
            "LOCAL DEMO CREDENTIALS - DO NOT SHARE OR COMMIT\nCopy the value after 'Password: ' exactly, without surrounding quotes.\n\n"
            + string.Join("\n\n", accounts.Select(account => $"Role: {account.Role}\nEmail: {account.Email}\nPassword: {account.Password}")) + "\n");
        Console.WriteLine("Demo accounts are ready. Copyable credentials are in ignored .local/demo-accounts.txt.");
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("Identity setup failed: " + string.Join(", ", result.Errors.Select(error => error.Code)));
    }

    private sealed record DemoAccount(string Email, string Password, string Role, string DisplayName);
}
