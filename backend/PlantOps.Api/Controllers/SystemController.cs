using Microsoft.AspNetCore.Mvc;

namespace PlantOps.Api.Controllers;

[ApiController]
[Route("api/system")]
public sealed class SystemController : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<SystemStatus> GetStatus() => Ok(new SystemStatus(
        "PlantOps API",
        "Persistence",
        DateTimeOffset.UtcNow));
}

public sealed record SystemStatus(string Service, string Stage, DateTimeOffset TimestampUtc);
