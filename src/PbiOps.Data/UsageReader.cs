using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;
using PbiOps.Core.Usage;

namespace PbiOps.Data;

/// <summary>How much of the period the activity log has been read for.</summary>
/// <param name="On">False when an owner switched reading the activity log off.</param>
/// <param name="DaysRead">Days of the period whose activity log was read.</param>
/// <param name="ReadThrough">The latest day read. Null when none has been.</param>
/// <param name="Complete">True when enough of the period was read to say that something was not opened.</param>
public sealed record UsageReading(bool On, DateOnly From, DateOnly To, int DaysRead, DateOnly? ReadThrough, bool Complete);

/// <param name="Views">Opened in Power BI, from the activity log.</param>
/// <param name="Embeds">Embed tokens PBI-Ops issued for the host product.</param>
/// <param name="Exports">Exports PBI-Ops started.</param>
public sealed record UsageCounts(int Views, int Embeds, int Exports)
{
    public static UsageCounts None { get; } = new(0, 0, 0);

    /// <summary>Opened by someone: in Power BI, in the host product, or to export it.</summary>
    public int Opened => Views + Embeds + Exports;

    public UsageCounts Add(UsageCounts other) => new(Views + other.Views, Embeds + other.Embeds, Exports + other.Exports);
}

/// <param name="Read">True when the activity log of the day was read, so its views are known. Today never is.</param>
public sealed record DayUsage(DateOnly Day, UsageCounts Counts, bool Read);

/// <param name="DaysOpened">Days of the period on which anything of it was opened.</param>
/// <param name="ReportsOpened">How many of its reports were opened.</param>
public sealed record CustomerUsage(Guid CustomerId, string Name, UsageCounts Counts, int DaysOpened, DateOnly? LastOpened, int ReportsOpened, int Reports);

/// <param name="MostViewers">The most people who opened it in Power BI on one day.</param>
public sealed record ReportUsageSummary(
    Guid ReportId, string Name, ReportKind Kind, Guid WorkspaceId, string? Environment,
    UsageCounts Counts, int MostViewers, DateOnly? LastOpened);

/// <param name="Customers">Customers that have it.</param>
/// <param name="OpenedBy">Customers that opened it in the period.</param>
public sealed record ItemUsage(string Name, CatalogKind Kind, int Customers, int OpenedBy, UsageCounts Counts);

/// <summary>What the findings about usage look at. Empty unless enough of the period was read.</summary>
/// <param name="Inactive">Customers that have reports and opened none.</param>
/// <param name="Unopened">Standard reports no customer opened, with how many customers have them.</param>
public sealed record UnusedFacts(IReadOnlyList<Guid> Inactive, IReadOnlyList<(CatalogKey Key, int Customers)> Unopened)
{
    public static UnusedFacts None { get; } = new([], []);
}

public sealed record FleetUsage(
    UsageReading Reading, UsageCounts Totals, IReadOnlyList<DayUsage> Days, IReadOnlyList<CustomerUsage> Customers, IReadOnlyList<ItemUsage> Items);

public sealed record OneCustomerUsage(
    UsageReading Reading, UsageCounts Totals, IReadOnlyList<DayUsage> Days, IReadOnlyList<ReportUsageSummary> Reports);

/// <summary>Reads how reports were used over the last four weeks. Counts only: no one who opened anything is stored.</summary>
public sealed class UsageReader(FleetDbContext db, CatalogReader catalog, TimeProvider time)
{
    public async Task<UsageReading> ReadingAsync(CancellationToken cancellationToken) => (await ReadDaysAsync(cancellationToken)).Reading;

    private async Task<(UsageReading Reading, HashSet<DateOnly> Read)> ReadDaysAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var from = UsagePeriod.Start(now);
        var to = UsagePeriod.Today(now);
        var connection = await db.Connections.AsNoTracking().Select(x => new { x.Id, x.ReadsUsage }).SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return (new UsageReading(false, from, to, 0, null, false), []);

        var read = await db.UsageDays.AsNoTracking().Where(x => x.ConnectionId == connection.Id && x.Day >= from).Select(x => x.Day).ToListAsync(cancellationToken);
        return (new UsageReading(
            connection.ReadsUsage, from, to, read.Count, read.Count == 0 ? null : read.Max(),
            connection.ReadsUsage && read.Count >= UsagePeriod.DaysForFindings), [.. read]);
    }

    /// <param name="snapshot">The catalog, when the caller has read it already.</param>
    public async Task<FleetUsage> FleetAsync(CancellationToken cancellationToken, CatalogSnapshot? snapshot = null)
    {
        var (reading, read) = await ReadDaysAsync(cancellationToken);
        var period = Period(reading);

        // Per workspace and day: small enough to bring over whole, and it answers the days, the customers and the totals.
        var byWorkspaceDay = await period
            .GroupBy(x => new { x.WorkspaceId, x.Day })
            .Select(g => new { g.Key.WorkspaceId, g.Key.Day, Views = g.Sum(x => x.Views), Embeds = g.Sum(x => x.Embeds), Exports = g.Sum(x => x.Exports) })
            .ToListAsync(cancellationToken);
        var byReport = await ByReportAsync(period, cancellationToken);

        var workspaces = await db.Workspaces.AsNoTracking()
            .Select(x => new { x.Id, x.CustomerId, x.RemovedAt }).ToDictionaryAsync(x => x.Id, cancellationToken);
        var reports = await db.Reports.AsNoTracking().Where(x => x.RemovedAt == null)
            .Select(x => new { x.Id, x.Name, x.Kind, x.WorkspaceId }).ToListAsync(cancellationToken);

        var days = Enumerable.Range(0, UsagePeriod.Days).Select(i => reading.From.AddDays(i))
            .Select(day => new DayUsage(day, byWorkspaceDay.Where(x => x.Day == day)
                .Aggregate(UsageCounts.None, (sum, x) => sum.Add(new UsageCounts(x.Views, x.Embeds, x.Exports))), read.Contains(day)))
            .ToList();

        Guid? CustomerOf(Guid workspaceId) => workspaces.GetValueOrDefault(workspaceId)?.CustomerId;
        var perCustomerDay = byWorkspaceDay.Where(x => CustomerOf(x.WorkspaceId) is not null)
            .GroupBy(x => CustomerOf(x.WorkspaceId)!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var reportsOf = reports.Where(x => CustomerOf(x.WorkspaceId) is not null).ToLookup(x => CustomerOf(x.WorkspaceId)!.Value);

        var customers = (await db.Customers.AsNoTracking().Select(x => new { x.Id, x.DisplayName }).ToListAsync(cancellationToken))
            .Select(customer =>
            {
                var rows = perCustomerDay.GetValueOrDefault(customer.Id) ?? [];
                var counts = rows.Aggregate(UsageCounts.None, (sum, x) => sum.Add(new UsageCounts(x.Views, x.Embeds, x.Exports)));
                var opened = rows.Where(x => x.Views + x.Embeds + x.Exports > 0).Select(x => x.Day).Distinct().ToList();
                var own = reportsOf[customer.Id].ToList();
                return new CustomerUsage(
                    customer.Id, customer.DisplayName, counts, opened.Count, opened.Count == 0 ? null : opened.Max(),
                    own.Count(x => byReport.TryGetValue(x.Id, out var used) && used.Counts.Opened > 0), own.Count);
            })
            .OrderBy(x => x.Counts.Opened).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Standard reports across the fleet, by name, as the catalog knows them: who has each, and who opened it.
        snapshot ??= await catalog.ReadAsync(cancellationToken);
        var standard = snapshot.Catalog.Standard.Where(x => x.Kind != CatalogKind.SemanticModel).ToHashSet();
        var mains = reports.Where(x => workspaces.GetValueOrDefault(x.WorkspaceId) is { CustomerId: not null })
            .Select(x => new { Key = new CatalogKey(x.Name, x.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport), x.Id, Customer = CustomerOf(x.WorkspaceId)!.Value })
            .Where(x => standard.Contains(x.Key))
            .ToLookup(x => x.Key);

        var items = standard
            .Select(key =>
            {
                var held = mains[key].ToList();
                var counts = held.Aggregate(UsageCounts.None, (sum, x) => sum.Add(byReport.GetValueOrDefault(x.Id)?.Counts ?? UsageCounts.None));
                var openedBy = held.Where(x => byReport.GetValueOrDefault(x.Id)?.Counts.Opened > 0).Select(x => x.Customer).Distinct().Count();
                return new ItemUsage(key.Name, key.Kind, held.Select(x => x.Customer).Distinct().Count(), openedBy, counts);
            })
            .OrderBy(x => x.OpenedBy).ThenBy(x => x.Counts.Opened).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totals = days.Aggregate(UsageCounts.None, (sum, x) => sum.Add(x.Counts));
        return new FleetUsage(reading, totals, days, customers, items);
    }

    /// <returns>Null when there is no such customer.</returns>
    public async Task<OneCustomerUsage?> CustomerAsync(Guid customerId, CancellationToken cancellationToken)
    {
        if (!await db.Customers.AnyAsync(x => x.Id == customerId, cancellationToken)) return null;

        var (reading, read) = await ReadDaysAsync(cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.CustomerId == customerId && x.RemovedAt == null)
            .Select(x => new { x.Id, x.Environment }).ToDictionaryAsync(x => x.Id, cancellationToken);
        var ids = workspaces.Keys.ToList();

        var rows = await Period(reading).Where(x => ids.Contains(x.WorkspaceId))
            .Select(x => new { x.ReportId, x.Day, x.Views, x.Viewers, x.Embeds, x.Exports }).ToListAsync(cancellationToken);
        var reports = await db.Reports.AsNoTracking().Where(x => ids.Contains(x.WorkspaceId) && x.RemovedAt == null)
            .Select(x => new { x.Id, x.Name, x.Kind, x.WorkspaceId }).ToListAsync(cancellationToken);

        static UsageCounts Counts(int views, int embeds, int exports) => new(views, embeds, exports);
        var byReport = rows.ToLookup(x => x.ReportId);
        var summaries = reports
            .Select(report =>
            {
                var used = byReport[report.Id].ToList();
                var opened = used.Where(x => x.Views + x.Embeds + x.Exports > 0).Select(x => x.Day).ToList();
                var workspace = workspaces[report.WorkspaceId];
                return new ReportUsageSummary(
                    report.Id, report.Name, report.Kind, report.WorkspaceId, workspace.Environment,
                    used.Aggregate(UsageCounts.None, (sum, x) => sum.Add(Counts(x.Views, x.Embeds, x.Exports))),
                    used.Count == 0 ? 0 : used.Max(x => x.Viewers), opened.Count == 0 ? null : opened.Max());
            })
            .OrderByDescending(x => x.Counts.Opened).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var days = Enumerable.Range(0, UsagePeriod.Days).Select(i => reading.From.AddDays(i))
            .Select(day => new DayUsage(day, rows.Where(x => x.Day == day).Aggregate(UsageCounts.None, (sum, x) => sum.Add(Counts(x.Views, x.Embeds, x.Exports))), read.Contains(day)))
            .ToList();
        return new OneCustomerUsage(reading, days.Aggregate(UsageCounts.None, (sum, x) => sum.Add(x.Counts)), days, summaries);
    }

    /// <summary>
    /// What the findings need: customers that opened nothing in the period, and standard reports no customer opened.
    /// Empty unless enough of the period was read to say so.
    /// </summary>
    public async Task<UnusedFacts> UnusedAsync(CatalogSnapshot snapshot, CancellationToken cancellationToken)
    {
        var reading = await ReadingAsync(cancellationToken);
        if (!reading.Complete) return UnusedFacts.None;

        // This runs with every reading of the findings, so it asks only what it needs: which reports were opened at all.
        var openedReports = (await Period(reading).Where(x => x.Views + x.Embeds + x.Exports > 0)
            .Select(x => x.ReportId).Distinct().ToListAsync(cancellationToken)).ToHashSet();

        var reports = await db.Reports.AsNoTracking().Where(x => x.RemovedAt == null)
            .Join(db.Workspaces.Where(w => w.RemovedAt == null && w.CustomerId != null), r => r.WorkspaceId, w => w.Id,
                (r, w) => new { r.Id, r.Name, r.Kind, CustomerId = w.CustomerId!.Value })
            .ToListAsync(cancellationToken);

        // A customer with no reports at all is already a finding of its own; one that has reports and opened none is this one.
        var inactive = reports.GroupBy(x => x.CustomerId).Where(g => !g.Any(x => openedReports.Contains(x.Id))).Select(g => g.Key).ToList();

        var standard = snapshot.Catalog.Standard.Where(x => x.Kind != CatalogKind.SemanticModel).ToHashSet();
        var unopened = reports
            .GroupBy(x => new CatalogKey(x.Name, x.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport))
            .Where(g => standard.Contains(g.Key) && !g.Any(x => openedReports.Contains(x.Id)))
            .Select(g => (g.Key, g.Select(x => x.CustomerId).Distinct().Count()))
            .OrderBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new UnusedFacts(inactive, unopened);
    }

    private IQueryable<ReportUsage> Period(UsageReading reading) =>
        db.ReportUsage.AsNoTracking().Where(x => x.Day >= reading.From && x.Day <= reading.To);

    private sealed record ReportTotals(UsageCounts Counts);

    private static async Task<Dictionary<Guid, ReportTotals>> ByReportAsync(IQueryable<ReportUsage> period, CancellationToken cancellationToken) =>
        (await period.GroupBy(x => x.ReportId)
            .Select(g => new { g.Key, Views = g.Sum(x => x.Views), Embeds = g.Sum(x => x.Embeds), Exports = g.Sum(x => x.Exports) })
            .ToListAsync(cancellationToken))
        .ToDictionary(x => x.Key, x => new ReportTotals(new UsageCounts(x.Views, x.Embeds, x.Exports)));
}
