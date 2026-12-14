using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed class MaintenanceDto
{
    public Guid Id { get; init; }
    public Guid MachineId { get; init; }
    public string MachineCode { get; init; } = string.Empty;
    public string MachineName { get; init; } = string.Empty;
    public Guid? AlertId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public MaintenanceStatus Status { get; init; }
    public string CreatedByUserId { get; init; } = string.Empty;
    public string CreatedByName { get; init; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; init; }
    public string? StartedByUserId { get; init; }
    public string? StartedByName { get; init; }
    public DateTimeOffset? StartedAtUtc { get; init; }
    public string? CompletedByUserId { get; init; }
    public string? CompletedByName { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public string? CompletionNotes { get; init; }
    public byte[] RowVersion { get; init; } = [];
}

public sealed class MaintenanceQueryService(PlantOpsDbContext database)
{
    public IQueryable<MaintenanceDto> Query() =>
        from work in database.MaintenanceRecords.AsNoTracking()
        join machine in database.Machines on work.MachineId equals machine.Id
        join creator in database.Users on work.CreatedByUserId equals creator.Id
        join starter in database.Users on work.StartedByUserId equals starter.Id into starters
        from starter in starters.DefaultIfEmpty()
        join completer in database.Users on work.CompletedByUserId equals completer.Id into completers
        from completer in completers.DefaultIfEmpty()
        select new MaintenanceDto
        {
            Id = work.Id, MachineId = work.MachineId, MachineCode = machine.Code, MachineName = machine.Name,
            AlertId = work.AlertId, Title = work.Title, Description = work.Description, Status = work.Status,
            CreatedByUserId = creator.Id, CreatedByName = creator.DisplayName, CreatedAtUtc = work.CreatedAtUtc,
            StartedByUserId = work.StartedByUserId, StartedByName = starter == null ? null : starter.DisplayName, StartedAtUtc = work.StartedAtUtc,
            CompletedByUserId = work.CompletedByUserId, CompletedByName = completer == null ? null : completer.DisplayName,
            CompletedAtUtc = work.CompletedAtUtc, CompletionNotes = work.CompletionNotes, RowVersion = work.RowVersion
        };
}
