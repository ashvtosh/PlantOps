using Microsoft.AspNetCore.Identity;

namespace PlantOps.Api.Security;

public static class IdentityConfiguration
{
    public static void Configure(IdentityOptions options)
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
        options.Lockout.AllowedForNewUsers = true;
    }
}

public static class AppRoles
{
    public const string Operator = "Operator";
    public const string Supervisor = "Supervisor";
}

public static class RolePolicies
{
    public const string Operator = "OperatorAccess";
    public const string Supervisor = "SupervisorAccess";
}
