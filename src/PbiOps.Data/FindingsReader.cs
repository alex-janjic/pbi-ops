using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;

namespace PbiOps.Data;

/// <summary>Every finding as of now, which of them the operator dismissed, and the facts they came from.</summary>
public sealed class FindingsSnapshot
{
    private readonly ILookup<Guid, Finding> _openByCustomer;
    private readonly HashSet<Guid> _customersWithModels;

    public FindingsSnapshot(FleetFacts facts, IReadOnlyList<Finding> all, IReadOnlyDictionary<string, DateTimeOffset> dismissed)
    {
        Facts = facts;
        All = all;
        Dismissed = dismissed;
        _openByCustomer = all.Where(x => x.CustomerId is not null && !dismissed.ContainsKey(x.Key)).ToLookup(x => x.CustomerId!.Value);

        var customerOf = facts.Workspaces.Where(x => x.CustomerId is not null).ToDictionary(x => x.Id, x => x.CustomerId!.Value);
        _customersWithModels = [.. facts.Models.Where(x => customerOf.ContainsKey(x.WorkspaceId)).Select(x => customerOf[x.WorkspaceId])];
    }

    public FleetFacts Facts { get; }

    public IReadOnlyList<Finding> All { get; }

    /// <summary>When each dismissed finding was dismissed, by <see cref="Finding.Key"/>.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Dismissed { get; }

    public IEnumerable<Finding> Open => All.Where(x => !Dismissed.ContainsKey(x.Key));

    /// <summary>A customer's health: the roll-up of its findings that have not been dismissed.</summary>
    public CustomerHealth HealthOf(Guid customerId) => CustomerHealthRules.FromFindings(
        [.. _openByCustomer[customerId]], refreshIsUnknown: !Facts.RefreshWasRead && _customersWithModels.Contains(customerId));
}

/// <summary>Reads what the rules look at from the imported estate and evaluates them. It never calls Power BI.</summary>
public sealed class FindingsReader(
    FleetDbContext db, CatalogReader catalog, ConnectionUsageReader connections, UsageReader opened, FreshnessReader freshness, SubscriptionReader subscriptions)
{
    public async Task<FindingsSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var facts = await ReadFactsAsync(cancellationToken);
        var dismissed = await db.FindingDismissals.AsNoTracking().ToDictionaryAsync(x => x.Key, x => x.DismissedAt, cancellationToken);
        return new FindingsSnapshot(facts, FindingRules.Evaluate(facts), dismissed);
    }

    /// <summary>
    /// Forgets dismissals of findings that no longer exist. Run after an import, so a problem that was
    /// dismissed, went away and later comes back is shown again instead of staying hidden.
    /// </summary>
    public async Task<int> PruneDismissalsAsync(CancellationToken cancellationToken)
    {
        var current = FindingRules.Evaluate(await ReadFactsAsync(cancellationToken)).Select(x => x.Key).ToHashSet();
        var stale = (await db.FindingDismissals.ToListAsync(cancellationToken)).Where(x => !current.Contains(x.Key)).ToList();
        if (stale.Count == 0) return 0;

        db.FindingDismissals.RemoveRange(stale);
        await db.SaveChangesAsync(cancellationToken);
        return stale.Count;
    }

    private async Task<FleetFacts> ReadFactsAsync(CancellationToken cancellationToken)
    {
        var standard = await catalog.ReadAsync(cancellationToken);
        var usage = await connections.ReadAsync(cancellationToken);

        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null).ToListAsync(cancellationToken);
        var known = workspaces.Select(x => x.Id).ToHashSet();
        var reports = await db.Reports.Where(x => x.RemovedAt == null)
            .GroupBy(x => x.WorkspaceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        var models = await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null)
            .Select(x => new ModelFact(x.Id, x.Name, x.WorkspaceId, x.LastRefreshStatus, x.RefreshScheduleEnabled))
            .ToListAsync(cancellationToken);

        var access = (await db.WorkspaceAccess.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(x => x.WorkspaceId);
        var baseline = AccessBaseline.Find(workspaces.ToDictionary(
            x => x.Id, x => (IReadOnlyList<Grant>)[.. access[x.Id].Select(a => new Grant(a.PrincipalId, a.DisplayName, a.Kind, a.Role))]));
        static string Say(Grant grant) => $"{grant.DisplayName} ({grant.Role})";

        // Refresh state is only trusted when the last import that got that far actually read it.
        var finished = await db.SyncRuns.AsNoTracking().Where(x => x.Status != SyncStatus.Running)
            .OrderByDescending(x => x.StartedAt).Take(20).ToListAsync(cancellationToken);
        var good = finished.FirstOrDefault(x => x.Status is SyncStatus.Succeeded or SyncStatus.PartlySucceeded);

        var failed = new List<(string, string)>();
        if (finished.FirstOrDefault() is { Status: SyncStatus.Failed } latest)
        {
            failed.Add(("import", $"The last import failed, so what is shown may be out of date. {latest.Error}".TrimEnd()));
        }

        failed.AddRange((good?.Steps ?? []).Where(x => x.Status != StepStatus.Succeeded).Select(x => (x.Name, x.Status == StepStatus.Skipped
            ? $"The last import skipped this part. {x.Detail}".TrimEnd()
            : $"The last import could not read this part, so what is shown for it may be out of date. {x.Detail}".TrimEnd())));

        var unused = await opened.UnusedAsync(standard, cancellationToken);
        var promise = await freshness.PromiseHoursAsync(cancellationToken);
        // Ages are only vouched for when the last import read refresh state.
        var refreshRead = good?.Steps.Any(x => x.Name == SyncSteps.Refresh && x.Status == StepStatus.Succeeded) ?? false;
        var stale = refreshRead ? (await freshness.NowAsync(promise, cancellationToken)).Where(x => x.Status == Core.Freshness.FreshnessStatus.Stale).ToList() : [];
        var subscribed = (await subscriptions.ReadAsync(cancellationToken))
            .Where(x => x.State != SubscriptionState.Sending)
            .Select(x => new SubscriptionFact(x.Id, x.Title, x.ReportId, x.Report, x.ReportKind == Core.Fleet.ReportKind.Paginated, x.WorkspaceId, x.Owner, x.State, x.EndsAt))
            .ToList();
        var expected = await db.ExpectedCustomers.AsNoTracking().OrderBy(x => x.Key).Select(x => new ExpectedFact(x.Key, x.Name)).ToListAsync(cancellationToken);

        return new FleetFacts(
            standard.Customers,
            [.. workspaces.Select(x => new WorkspaceFact(x.Id, x.Name, x.CustomerId, reports.GetValueOrDefault(x.Id)))],
            [.. models.Where(x => known.Contains(x.WorkspaceId))],
            standard.Missing,
            [.. usage.Connections.Select(x => new ConnectionFact(x.Connection.Id, x.Connection.Name, x.Connection.Type, x.CustomerIds, x.NamePattern))],
            usage.Unseen,
            [.. baseline.Exceptions.Select(x => new AccessFact(x.WorkspaceId, [.. x.Extra.Select(Say)], [.. x.Missing.Select(Say)]))],
            usage.CustomersWithModelData,
            good?.Steps.Any(x => x.Name == SyncSteps.Refresh && x.Status == StepStatus.Succeeded) ?? false,
            failed)
        {
            Expected = expected,
            Subscriptions = subscribed,
            Inactive = unused.Inactive,
            Unopened = unused.Unopened,
            Stale = stale,
            PromiseHours = promise,
            MissingFromPack = standard.Missing.ToDictionary(
                x => x.Key,
                x => (IReadOnlyDictionary<CatalogKey, string>)x.Value
                    .Select(key => (Key: key, Pack: standard.Expected.PackOf(x.Key, key)))
                    .Where(item => item.Pack is not null)
                    .ToDictionary(item => item.Key, item => item.Pack!)),
            Ungiven = standard.Ungiven,
            MissingWhere = !standard.SeveralEnvironments
                ? new Dictionary<Guid, IReadOnlyDictionary<CatalogKey, string>>()
                : standard.MissingIn.ToDictionary(
                    x => x.Key,
                    x => (IReadOnlyDictionary<CatalogKey, string>)x.Value.Where(m => m.Environment is not null).GroupBy(m => m.Key)
                        .ToDictionary(g => g.Key, g => string.Join(" and ", g.Select(m => m.Environment!).Distinct().Order(StringComparer.OrdinalIgnoreCase)))),
        };
    }
}
