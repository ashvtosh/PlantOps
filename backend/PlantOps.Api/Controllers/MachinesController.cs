using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;
using PlantOps.Api.Security;
using PlantOps.Api.Services;

namespace PlantOps.Api.Controllers;

[ApiController, Route("api/machines"), Authorize(Policy = RolePolicies.Operator)]
public sealed class MachinesController(MachineQueryService queries, PlantOpsDbContext database) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(await queries.ListAsync(cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        var machine = (await queries.ListAsync(cancellationToken)).SingleOrDefault(machine => machine.Id == id);
        return machine is null ? NotFound() : Ok(machine);
    }

    [HttpGet("{id:guid}/telemetry")]
    public async Task<IActionResult> Telemetry(Guid id, [FromQuery, Range(1, 120)] int limit = 60, CancellationToken cancellationToken = default)
    {
        if (!await database.Machines.AnyAsync(machine => machine.Id == id, cancellationToken)) return NotFound();
        var rows = await database.TelemetryReadings.AsNoTracking().Where(reading => reading.MachineId == id)
            .OrderByDescending(reading => reading.RecordedAtUtc).ThenByDescending(reading => reading.Id).Take(limit).ToListAsync(cancellationToken);
        rows.Reverse();
        return Ok(rows.Select(MachineQueryService.ToDto));
    }
}

[ApiController, Route("api/dashboard"), Authorize(Policy = RolePolicies.Operator)]
public sealed class DashboardController(MachineQueryService queries, IOptions<SimulatorOptions> options, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var machines = await queries.ListAsync(cancellationToken);
        return Ok(new
        {
            generatedAtUtc = clock.GetUtcNow(), machines,
            summary = new
            {
                total = machines.Count, running = machines.Count(machine => machine.Status == MachineStatus.Running),
                attention = machines.Count(machine => machine.Condition == "Attention"),
                maintenance = machines.Count(machine => machine.Status == MachineStatus.UnderMaintenance),
                stale = machines.Count(machine => machine.Condition is "Stale" or "NoData")
            },
            simulator = new { options.Value.Enabled, options.Value.IntervalSeconds }
        });
    }
}

[ApiController, Route("api/simulation"), Authorize(Policy = RolePolicies.Supervisor)]
public sealed class SimulationController(SimulatorService simulator, IOptions<SimulatorOptions> options) : ControllerBase
{
    [HttpPost("generate")]
    public async Task<IActionResult> Generate(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) return Conflict(new { message = "Simulation is disabled in this environment." });
        return Ok(new { generated = await simulator.GenerateAsync(cancellationToken) });
    }

    [HttpPost("machines/{id:guid}/scenario")]
    public async Task<IActionResult> Scenario(Guid id, ScenarioRequest request, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) return Conflict(new { message = "Simulation is disabled in this environment." });
        if (request.Scenario == SimulationScenario.None || !Enum.IsDefined(request.Scenario)) return BadRequest(new { message = "Choose a valid simulation scenario." });
        return await simulator.ChangeScenarioAsync(id, request.Scenario, cancellationToken) ? NoContent() : NotFound();
    }
}

public sealed record ScenarioRequest(SimulationScenario Scenario);
