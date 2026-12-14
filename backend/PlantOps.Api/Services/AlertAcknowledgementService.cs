using Microsoft.EntityFrameworkCore;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public enum AcknowledgementResult { Acknowledged, AlreadyAcknowledged, NotFound, Closed, Conflict }

public sealed class AlertAcknowledgementService(PlantOpsDbContext database, TimeProvider clock)
{
    public async Task<AcknowledgementResult> AcknowledgeAsync(Guid id, byte[] expectedVersion, string userId, CancellationToken cancellationToken)
    {
        var alert = await database.Alerts.SingleOrDefaultAsync(alert => alert.Id == id, cancellationToken);
        if (alert is null) return AcknowledgementResult.NotFound;
        if (alert.Status == AlertStatus.Closed) return AcknowledgementResult.Closed;
        if (alert.Status == AlertStatus.Acknowledged) return AcknowledgementResult.AlreadyAcknowledged;
        if (!alert.RowVersion.SequenceEqual(expectedVersion)) return AcknowledgementResult.Conflict;

        database.Entry(alert).Property(candidate => candidate.RowVersion).OriginalValue = expectedVersion;
        alert.Status = AlertStatus.Acknowledged;
        alert.AcknowledgedAtUtc = clock.GetUtcNow();
        alert.AcknowledgedByUserId = userId;
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return AcknowledgementResult.Acknowledged;
        }
        catch (DbUpdateConcurrencyException)
        {
            database.ChangeTracker.Clear();
            var current = await database.Alerts.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            return current?.Status == AlertStatus.Acknowledged ? AcknowledgementResult.AlreadyAcknowledged : AcknowledgementResult.Conflict;
        }
    }
}
