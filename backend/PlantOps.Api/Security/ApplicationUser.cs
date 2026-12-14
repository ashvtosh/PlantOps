using Microsoft.AspNetCore.Identity;

namespace PlantOps.Api.Security;

public sealed class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
}
