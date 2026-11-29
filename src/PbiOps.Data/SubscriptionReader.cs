using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;

namespace PbiOps.Data;

/// <summary>One Power BI subscription on an imported report, with what it sends and where it stands today.</summary>
/// <param name="Owner">Who set it up, by name. Power BI sends it as this person.</param>
/// <param name="OwnerHasAccess">Whether the owner is listed by name with access to the workspace of the report it sends.</param>
/// <param name="ReadAt">When its owner's subscriptions were last read and it was among them.</param>
public sealed record SubscriptionRow(
    Guid Id, string Title, Guid ReportId, string Report, ReportKind ReportKind, Guid WorkspaceId, string Workspace,
    Guid? CustomerId, string? Customer, string Owner, bool OwnerHasAccess, bool Enabled, string? Frequency, string? Format,
    DateTimeOffset? EndsAt, DateTimeOffset ReadAt, SubscriptionState State);

/// <summary>How far the reading of subscriptions has got.</summary>
/// <param name="People">People whose subscriptions are read: those with access by name, and owners of subscriptions read before.</param>
/// <param name="Read">How many of them have been read at least once.</param>
/// <param name="LastReadAt">When someone's subscriptions were last read. Null until they have been.</param>
public sealed record SubscriptionReading(int People, int Read, DateTimeOffset? LastReadAt);

/// <summary>Reads the subscriptions the imports stored. It never calls Power BI.</summary>
public sealed class SubscriptionReader(FleetDbContext db, TimeProvider time)
{
    public async Task<IReadOnlyList<SubscriptionRow>> ReadAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = await (
            from subscription in db.Subscriptions.AsNoTracking()
            join report in db.Reports.AsNoTracking() on subscription.ReportId equals report.Id
            join workspace in db.Workspaces.AsNoTracking() on subscription.WorkspaceId equals workspace.Id
            where report.RemovedAt == null && workspace.RemovedAt == null
            select new { Subscription = subscription, Report = report.Name, report.Kind, Workspace = workspace.Name, workspace.CustomerId })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];

        var customers = await db.Customers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        var owners = (await db.SubscriptionOwners.AsNoTracking().Select(x => new { x.PersonId, x.DisplayName }).ToListAsync(cancellationToken))
            .GroupBy(x => x.PersonId).ToDictionary(g => g.Key, g => g.First().DisplayName);
        var ownerIds = rows.Select(x => x.Subscription.OwnerId).Distinct().ToList();
        var access = (await db.WorkspaceAccess.AsNoTracking()
                .Where(x => x.GraphId != null && ownerIds.Contains(x.GraphId.Value))
                .Select(x => new { x.WorkspaceId, x.GraphId }).ToListAsync(cancellationToken))
            .Select(x => (x.WorkspaceId, x.GraphId!.Value)).ToHashSet();

        return
        [
            .. rows.Select(x =>
            {
                var s = x.Subscription;
                var hasAccess = access.Contains((s.WorkspaceId, s.OwnerId));
                return new SubscriptionRow(
                    s.Id, s.Title, s.ReportId, x.Report, x.Kind, s.WorkspaceId, x.Workspace,
                    x.CustomerId, x.CustomerId is { } id ? customers.GetValueOrDefault(id) : null,
                    owners.GetValueOrDefault(s.OwnerId) is { Length: > 0 } name ? name : "someone no longer listed",
                    hasAccess, s.Enabled, s.Frequency, s.AttachmentFormat, s.EndsAt, s.ReadAt,
                    SubscriptionRules.StateOf(s.Enabled, s.EndsAt, hasAccess, now));
            })
            .OrderBy(x => x.Customer ?? x.Workspace, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Report, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase),
        ];
    }

    public async Task<SubscriptionReading> ReadingAsync(CancellationToken cancellationToken)
    {
        var owners = await db.SubscriptionOwners.AsNoTracking().Select(x => x.ReadAt).ToListAsync(cancellationToken);
        return new SubscriptionReading(owners.Count, owners.Count(x => x is not null), owners.Max());
    }
}
