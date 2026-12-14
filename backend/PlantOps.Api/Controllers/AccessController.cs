using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlantOps.Api.Security;

namespace PlantOps.Api.Controllers;

[ApiController]
[Route("api/access")]
public sealed class AccessController : ControllerBase
{
    [Authorize(Policy = RolePolicies.Operator)]
    [HttpGet("operator")]
    public IActionResult OperatorAccess() => Ok(new { message = "Operator access verified by the API." });

    [Authorize(Policy = RolePolicies.Supervisor)]
    [HttpGet("supervisor")]
    public IActionResult SupervisorAccess() => Ok(new { message = "Supervisor access verified by the API." });
}
