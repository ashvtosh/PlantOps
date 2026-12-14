using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Domain;
using PlantOps.Api.Security;
using PlantOps.Api.Services;

namespace PlantOps.Api.Controllers;

[ApiController, Route("api/alerts"), Authorize(Policy = RolePolicies.Operator)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AlertsController(AlertQueryService queries, AlertAcknowledgementService acknowledgements, AlertClosureService closure) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery, RegularExpression("^(Open|Active|Acknowledged|Closed|All)$")] string status = "Open",
        [FromQuery] Guid? machineId = null,
        [FromQuery, EnumDataType(typeof(AlertSeverity))] AlertSeverity? severity = null,
        [FromQuery, Range(1, 100)] int limit = 50,
        [FromQuery, Range(0, 100000)] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var query = queries.Query();
        if (machineId.HasValue) query = query.Where(alert => alert.MachineId == machineId.Value);
        if (severity.HasValue) query = query.Where(alert => alert.Severity == severity.Value);
        var grouped = await query.GroupBy(alert => alert.Status).Select(group => new { Status = group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        if (status == "Open") query = query.Where(alert => alert.Status != AlertStatus.Closed);
        else if (status != "All")
        {
            var expected = Enum.Parse<AlertStatus>(status);
            query = query.Where(alert => alert.Status == expected);
        }
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(alert => alert.RaisedAtUtc).ThenByDescending(alert => alert.Id)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return Ok(new { items, total, offset, limit, counts = new
        {
            active = grouped.Where(group => group.Status == AlertStatus.Active).Sum(group => group.Count),
            acknowledged = grouped.Where(group => group.Status == AlertStatus.Acknowledged).Sum(group => group.Count),
            closed = grouped.Where(group => group.Status == AlertStatus.Closed).Sum(group => group.Count)
        }});
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken cancellationToken)
    {
        var result = await queries.DetailAsync(id, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("{id:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(Guid id, AcknowledgeRequest request, CancellationToken cancellationToken)
    {
        byte[] version;
        try { version = Convert.FromBase64String(request.RowVersion); }
        catch (FormatException) { return BadRequest(new { message = "A valid alert row version is required." }); }
        if (version.Length != 8) return BadRequest(new { message = "A valid alert row version is required." });
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        return await acknowledgements.AcknowledgeAsync(id, version, userId, cancellationToken) switch
        {
            AcknowledgementResult.Acknowledged or AcknowledgementResult.AlreadyAcknowledged => NoContent(),
            AcknowledgementResult.NotFound => NotFound(),
            AcknowledgementResult.Closed => Conflict(new { message = "Closed alerts cannot be acknowledged." }),
            _ => Conflict(new { message = "The alert changed. Refresh it before retrying." })
        };
    }

    [Authorize(Policy = RolePolicies.Supervisor), HttpPost("{id:guid}/close")]
    public async Task<IActionResult> Close(Guid id, CloseAlertRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        await closure.CloseAsync(id, VersionTokens.Parse(request.RowVersion), request.Notes, userId, cancellationToken);
        return NoContent();
    }
}

public sealed record AcknowledgeRequest([Required, StringLength(24)] string RowVersion);
public sealed record CloseAlertRequest([Required, StringLength(24)] string RowVersion, [Required, StringLength(2000, MinimumLength = 5)] string Notes);
