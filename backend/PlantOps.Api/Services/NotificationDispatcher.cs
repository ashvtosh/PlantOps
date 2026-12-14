using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PlantOps.Api.Data;
using PlantOps.Api.Domain;

namespace PlantOps.Api.Services;

public sealed class NotificationDispatcher(IServiceScopeFactory scopeFactory, IWebhookTransport transport, IOptions<WebhookOptions> options, TimeProvider clock)
{
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) return 0;
        var processed = 0;
        for (var index = 0; index < 10; index++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<PlantOpsDbContext>();
            var now = clock.GetUtcNow();
            var due = database.AlertNotifications.Where(notification =>
                notification.State == NotificationState.Pending && notification.NextAttemptAtUtc <= now
                || notification.State == NotificationState.Sending && notification.LeaseUntilUtc < now);
            var candidate = await due.OrderBy(notification => notification.CreatedAtUtc)
                .Select(notification => new { notification.Id, notification.AttemptCount }).FirstOrDefaultAsync(cancellationToken);
            if (candidate is null) break;
            var id = candidate.Id;
            if (candidate.AttemptCount >= options.Value.MaxAttempts)
            {
                await due.Where(notification => notification.Id == id).ExecuteUpdateAsync(set => set
                    .SetProperty(notification => notification.State, NotificationState.Failed)
                    .SetProperty(notification => notification.LastError, "Delivery lease expired after the maximum attempts.")
                    .SetProperty(notification => notification.LeaseId, (Guid?)null)
                    .SetProperty(notification => notification.LeaseUntilUtc, (DateTimeOffset?)null), cancellationToken);
                continue;
            }
            var leaseId = Guid.NewGuid();
            var leaseUntil = now.AddSeconds(options.Value.TimeoutSeconds + 30);
            var claimed = await due.Where(notification => notification.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(notification => notification.State, NotificationState.Sending)
                .SetProperty(notification => notification.LeaseId, leaseId)
                .SetProperty(notification => notification.LeaseUntilUtc, leaseUntil)
                .SetProperty(notification => notification.LastAttemptAtUtc, now)
                .SetProperty(notification => notification.AttemptCount, notification => notification.AttemptCount + 1), cancellationToken);
            if (claimed == 0) continue;
            var delivery = await database.AlertNotifications.AsNoTracking().SingleOrDefaultAsync(notification => notification.Id == id && notification.LeaseId == leaseId, cancellationToken);
            if (delivery is null) continue;
            var result = await transport.SendAsync(delivery.Id, delivery.PayloadJson, cancellationToken);
            var completedAt = clock.GetUtcNow();
            var retry = !result.Success && result.Retryable && delivery.AttemptCount < options.Value.MaxAttempts;
            var state = result.Success ? NotificationState.Sent : retry ? NotificationState.Pending : NotificationState.Failed;
            var next = completedAt + NotificationRetry.Delay(delivery.AttemptCount, options.Value.RetryBaseSeconds, result.RetryAfter);
            await database.AlertNotifications.Where(notification => notification.Id == id && notification.LeaseId == leaseId).ExecuteUpdateAsync(set => set
                .SetProperty(notification => notification.State, state)
                .SetProperty(notification => notification.NextAttemptAtUtc, next)
                .SetProperty(notification => notification.SentAtUtc, result.Success ? completedAt : (DateTimeOffset?)null)
                .SetProperty(notification => notification.LastStatusCode, result.StatusCode)
                .SetProperty(notification => notification.LastError, result.Error)
                .SetProperty(notification => notification.LeaseId, (Guid?)null)
                .SetProperty(notification => notification.LeaseUntilUtc, (DateTimeOffset?)null), cancellationToken);
            processed++;
        }
        return processed;
    }
}

public sealed class NotificationWorker(NotificationDispatcher dispatcher, IOptions<WebhookOptions> options, ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.PollSeconds));
        do
        {
            try { await dispatcher.ProcessBatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogWarning("Notification processing paused ({ErrorType}); saved alerts remain intact and the next tick will retry.", exception.GetType().Name); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
