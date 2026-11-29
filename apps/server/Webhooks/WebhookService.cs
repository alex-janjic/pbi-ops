using Microsoft.EntityFrameworkCore;
using PbiOps.Data;

namespace PbiOps.Server.Webhooks;

/// <summary>
/// Sends the deliveries that are due, in the background. A delivery that fails
/// is tried again later, a few times with growing gaps, and then given up; it
/// stays on record either way.
/// </summary>
internal sealed class WebhookService(IServiceScopeFactory scopes, WebhookOptions options, TimeProvider time, ILogger<WebhookService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.Poll, stoppingToken);
                await SendDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The webhook sender hit an error and carries on.");
            }
        }
    }

    private async Task SendDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<WebhookSender>();
        var now = time.GetUtcNow();

        var due = await db.WebhookDeliveries.Where(x => x.NextAttemptAt != null && x.NextAttemptAt <= now)
            .OrderBy(x => x.NextAttemptAt).Take(25).ToListAsync(cancellationToken);
        if (due.Count == 0) return;

        var webhooks = await db.Webhooks.AsNoTracking().ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var delivery in due)
        {
            if (!webhooks.TryGetValue(delivery.WebhookId, out var webhook)) continue;
            await sender.SendAsync(webhook, delivery, cancellationToken);
            // Saved one by one: a delivery that got through is never sent again because a later one failed to save.
            await db.SaveChangesAsync(cancellationToken);
            if (delivery.GivenUp) logger.LogWarning("Gave up delivering {Event} to a webhook after {Attempts} attempts: {Error}", delivery.Event, delivery.Attempts, delivery.LastError);
        }
    }
}
