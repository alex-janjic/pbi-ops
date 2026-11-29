using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Alerts;

namespace PbiOps.Data;

/// <summary>
/// Queues a message for every alert that asked for its topic. It is written to
/// the database first and sent by a background service, so it is not lost if
/// the server stops in between, and a slow mail server never holds up an import.
/// </summary>
public sealed class FleetAlerts(FleetDbContext db, TimeProvider time)
{
    /// <summary>Returns how many deliveries were queued.</summary>
    public async Task<int> QueueAsync(AlertMessage message, CancellationToken cancellationToken, Guid? onlyAlertId = null)
    {
        var alerts = await db.Alerts.AsNoTracking()
            .Where(x => onlyAlertId == null || x.Id == onlyAlertId)
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var queued = 0;

        foreach (var alert in alerts.Where(x => x.Wants(message.Topic)))
        {
            db.AlertDeliveries.Add(AlertDelivery.Create(alert.Id, message, now));
            queued++;
        }

        if (queued > 0) await db.SaveChangesAsync(cancellationToken);
        return queued;
    }

    public async Task QueueAsync(IEnumerable<AlertMessage> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages) await QueueAsync(message, cancellationToken);
    }

    /// <summary>True when there is at least one alert, so callers can skip working out what to say.</summary>
    public Task<bool> AnyAsync(CancellationToken cancellationToken) => db.Alerts.AnyAsync(cancellationToken);
}
