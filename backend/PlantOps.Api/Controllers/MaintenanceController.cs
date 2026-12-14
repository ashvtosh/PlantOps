using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Domain;
using PlantOps.Api.Security;
using PlantOps.Api.Services;

namespace PlantOps.Api.Controllers;

[ApiController, Route("api/maintenance"), Authorize(Policy = RolePolicies.Operator)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MaintenanceController(MaintenanceWorkflowService workflow, MaintenanceQueryService queries) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? machineId = null, [FromQuery] Guid? alertId = null,
        [FromQuery, EnumDataType(typeof(MaintenanceStatus))] MaintenanceStatus? status = null,
        [FromQuery, Range(1, 100)] int limit = 25, [FromQuery, Range(0, 100000)] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var query = queries.Query();
        if (machineId.HasValue) query = query.Where(record => record.MachineId == machineId.Value);
        if (alertId.HasValue) query = query.Where(record => record.AlertId == alertId.Value);
        if (status.HasValue) query = query.Where(record => record.Status == status.Value);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(record => record.CreatedAtUtc).ThenByDescending(record => record.Id).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return Ok(new { items, total, limit, offset });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken cancellationToken)
    {
        var result = await queries.Query().SingleOrDefaultAsync(record => record.Id == id, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [Authorize(Policy = RolePolicies.Supervisor), HttpPost]
    public async Task<IActionResult> Create(CreateMaintenanceRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        var id = await workflow.CreateAsync(request.MachineId, request.AlertId, request.Title, request.Description, userId, cancellationToken);
        return CreatedAtAction(nameof(Detail), new { id }, await queries.Query().SingleAsync(record => record.Id == id, cancellationToken));
    }

    [Authorize(Policy = RolePolicies.Supervisor), HttpPost("{id:guid}/start")]
    public async Task<IActionResult> Start(Guid id, VersionRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        await workflow.StartAsync(id, VersionTokens.Parse(request.RowVersion), userId, cancellationToken);
        return NoContent();
    }

    [Authorize(Policy = RolePolicies.Supervisor), HttpPost("{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CompleteMaintenanceRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        await workflow.CompleteAsync(id, VersionTokens.Parse(request.RowVersion), request.Notes, userId, cancellationToken);
        return NoContent();
    }
}

public sealed record CreateMaintenanceRequest(Guid MachineId, Guid? AlertId,
    [Required, StringLength(160, MinimumLength = 3)] string Title,
    [Required, StringLength(2000, MinimumLength = 5)] string Description);
public sealed record VersionRequest([Required, StringLength(24)] string RowVersion);
public sealed record CompleteMaintenanceRequest([Required, StringLength(24)] string RowVersion, [Required, StringLength(2000, MinimumLength = 5)] string Notes);

public static class VersionTokens
{
    public static byte[] Parse(string value)
    {
        byte[] result;
        try { result = Convert.FromBase64String(value); }
        catch (FormatException) { throw new WorkflowException("A valid record row version is required.", 400); }
        if (result.Length != 8) throw new WorkflowException("A valid record row version is required.", 400);
        return result;
    }
}
