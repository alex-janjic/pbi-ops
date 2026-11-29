using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;

namespace PbiOps.Data;

/// <param name="Customers">Every customer, by ID.</param>
/// <param name="Missing">What each customer should have and lacks: standard items, and items of the packs it was given.</param>
/// <param name="Expected">What each customer should have: the standard set and its packs.</param>
/// <param name="Ungiven">What each customer has from a pack it was not given.</param>
/// <param name="Seats">Every customer's place in every environment it is in.</param>
/// <param name="MissingIn">What each customer should have and lacks, environment by environment.</param>
public sealed record CatalogSnapshot(
    CatalogResult Catalog,
    IReadOnlyCollection<CustomerItem> Items,
    IReadOnlyDictionary<Guid, string> Customers,
    IReadOnlyDictionary<Guid, List<CatalogKey>> Missing,
    Expectations Expected,
    IReadOnlyDictionary<Guid, List<UngivenItem>> Ungiven,
    IReadOnlyCollection<Seat> Seats,
    IReadOnlyDictionary<Guid, List<MissingItem>> MissingIn)
{
    /// <summary>True when customers live in more than one environment, so what is missing has to say where.</summary>
    public bool SeveralEnvironments { get; } = Seats.Select(x => x.Environment?.ToLowerInvariant()).Where(x => x is not null).Distinct().Count() > 1;

    /// <summary>The places that hold at least one item. A place with nothing at all has not been set up, and says nothing about what is optional.</summary>
    public IReadOnlySet<Seat> Populated { get; } = Items.Select(x => new Seat(x.CustomerId, x.Environment)).ToHashSet();

    private HashSet<(Seat, CatalogKey)>? _held;

    /// <summary>Whether a customer has an item in one of its environments.</summary>
    public bool Has(Seat seat, CatalogKey key) =>
        (_held ??= Items.Select(x => (new Seat(x.CustomerId, x.Environment), x.Key)).ToHashSet()).Contains((seat, key));
}

/// <summary>Reads what customers have in their workspaces and works out the catalog from it.</summary>
public sealed class CatalogReader(FleetDbContext db)
{
    public async Task<CatalogSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var known = await db.Customers.AsNoTracking().Select(x => new { x.Id, x.Key, x.DisplayName }).ToListAsync(cancellationToken);
        var customers = known.ToDictionary(x => x.Id, x => x.DisplayName);

        var mains = db.Workspaces.Where(x => x.RemovedAt == null && x.CustomerId != null);

        var reports = await db.Reports.AsNoTracking().Where(x => x.RemovedAt == null)
            .Join(mains, r => r.WorkspaceId, w => w.Id, (r, w) => new { CustomerId = w.CustomerId!.Value, r.Name, r.Kind, r.ModifiedAt, w.Environment })
            .ToListAsync(cancellationToken);
        var models = await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null)
            .Join(mains, m => m.WorkspaceId, w => w.Id, (m, w) => new { CustomerId = w.CustomerId!.Value, m.Name, w.Environment })
            .ToListAsync(cancellationToken);

        List<CustomerItem> items =
        [
            .. reports.Select(x => new CustomerItem(
                x.CustomerId,
                new CatalogKey(x.Name, x.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport),
                x.ModifiedAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null, x.Environment)),
            .. models.Select(x => new CustomerItem(x.CustomerId, new CatalogKey(x.Name, CatalogKind.SemanticModel), null, x.Environment)),
        ];

        var decisions = await db.CatalogDecisions.AsNoTracking()
            .ToDictionaryAsync(x => new CatalogKey(x.Name, x.Kind), x => x.IsStandard, cancellationToken);

        // A report nobody has yet is in the catalog once a release of it is uploaded.
        var uploaded = (await db.Releases.AsNoTracking().Select(x => new { x.Name, x.Kind }).Distinct().ToListAsync(cancellationToken))
            .Select(x => new CatalogKey(x.Name, x.Kind)).ToList();

        // A pack is given to a customer by its key, so it stays given when customers are worked out again.
        var byKey = known.ToDictionary(x => x.Key, x => x.Id);
        var given = (await db.PackAssignments.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(x => x.PackId, x => x.CustomerKey);
        var packs = (await db.Packs.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken))
            .Select(x => new PackFact(
                x.Id, x.Name, [.. x.Items.Select(i => i.Key)],
                given[x.Id].Where(byKey.ContainsKey).Select(key => byKey[key]).ToHashSet(),
                given[x.Id].ToHashSet()))
            .ToList();

        var catalog = CatalogInference.Infer(items, decisions, uploaded, [.. packs.SelectMany(x => x.Items)]);
        var expected = new Expectations(catalog.Standard, packs);

        // A customer has a place in each environment it has a workspace in. One with no workspace
        // at all still counts once: it lacks everything it should have.
        var places = (await mains.AsNoTracking().Select(x => new { CustomerId = x.CustomerId!.Value, x.Environment }).Distinct().ToListAsync(cancellationToken))
            .Select(x => new Seat(x.CustomerId, x.Environment)).ToList();
        List<Seat> seats = [.. places, .. customers.Keys.Where(id => places.All(x => x.CustomerId != id)).Select(id => new Seat(id, null))];

        // Missing anywhere is missing: a report that is in production and not in UAT is still something to act on.
        var missingIn = expected.MissingIn(items, seats);
        return new CatalogSnapshot(
            catalog, items, customers, missingIn.ToDictionary(x => x.Key, x => x.Value.Select(m => m.Key).Distinct().ToList()),
            expected, expected.Ungiven(items), seats, missingIn);
    }
}
