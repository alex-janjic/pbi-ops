namespace PbiOps.Core.Catalog;

/// <summary>One report or model in a pack, by the name and kind that identify it across customers.</summary>
public sealed record PackItem(string Name, CatalogKind Kind)
{
    public CatalogKey Key => new(Name, Kind);
}

/// <summary>
/// A named set of reports and models that only some customers get: an add-on,
/// a module, a tier. The standard set is what every customer should have; a
/// pack is what the customers given it should have on top of that.
/// </summary>
public sealed class Pack
{
    public const int MaximumNameLength = 100;
    public const int MaximumItems = 500;

    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public string Name { get; private set; } = "";

    private readonly List<PackItem> _items = [];

    public IReadOnlyList<PackItem> Items => _items;

    public DateTimeOffset CreatedAt { get; private set; }

    private Pack() { }

    public static Pack Create(Guid connectionId, string name, IEnumerable<PackItem> items, DateTimeOffset now)
    {
        var pack = new Pack { Id = Guid.CreateVersion7(now), ConnectionId = connectionId, Name = name.Trim(), CreatedAt = now };
        pack.SetItems(items);
        return pack;
    }

    public void Rename(string name) => Name = name.Trim();

    public void SetItems(IEnumerable<PackItem> items)
    {
        var next = items.Distinct().OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _items.Clear();
        _items.AddRange(next);
    }
}

/// <summary>
/// That a customer has a pack. The customer is named by its key, not its ID, so a pack can be given to a
/// customer that is being onboarded and does not exist yet, and stays given when customers are worked out again.
/// </summary>
public sealed class PackAssignment
{
    public Guid PackId { get; private set; }

    /// <summary>The customer's name in lower case, as on <c>Customer.Key</c>.</summary>
    public string CustomerKey { get; private set; } = "";

    public DateTimeOffset AssignedAt { get; private set; }

    private PackAssignment() { }

    public static PackAssignment Create(Guid packId, string customerKey, DateTimeOffset now) =>
        new() { PackId = packId, CustomerKey = customerKey, AssignedAt = now };
}

/// <summary>A pack as the rules see it: what is in it and which customers have it.</summary>
/// <param name="CustomerIds">The customers that were given it and exist.</param>
/// <param name="CustomerKeys">
/// Everyone it was given to, by key: the customers that exist, and names no customer has yet. A pack can be given
/// to a customer before it is onboarded, and the onboarding then follows it.
/// </param>
public sealed record PackFact(
    Guid Id, string Name, IReadOnlyList<CatalogKey> Items, IReadOnlySet<Guid> CustomerIds, IReadOnlySet<string>? CustomerKeys = null);

/// <summary>An item a customer has from a pack it was not given, with the packs that hold it.</summary>
public sealed record UngivenItem(CatalogKey Key, IReadOnlyList<string> Packs);

/// <summary>
/// What each customer should have: the standard set, and on top of it the items of the packs it was given.
/// Comparing that with what a customer has gives the two ways it can differ: items that are missing, and
/// items from a pack it was not given.
/// </summary>
public sealed class Expectations
{
    private readonly IReadOnlyList<CatalogKey> _standard;
    private readonly HashSet<CatalogKey> _standardSet;
    private readonly IReadOnlyList<PackFact> _packs;
    private readonly ILookup<CatalogKey, PackFact> _holders;

    public Expectations(IEnumerable<CatalogKey> standard, IReadOnlyList<PackFact> packs)
    {
        _standard = [.. standard];
        _standardSet = [.. _standard];
        _packs = packs;
        _holders = packs.SelectMany(p => p.Items.Select(i => (Item: i, Pack: p))).ToLookup(x => x.Item, x => x.Pack);
    }

    public IReadOnlyList<PackFact> Packs => _packs;

    /// <summary>Everything this customer should have: the standard set first, then what its packs add.</summary>
    public IReadOnlyList<CatalogKey> Of(Guid customerId) =>
        [.. _standard, .. _packs.Where(x => x.CustomerIds.Contains(customerId)).SelectMany(x => x.Items).Where(x => !_standardSet.Contains(x)).Distinct()];

    /// <summary>The pack that makes this customer expect the item. Null when the item is standard, or not expected of it at all.</summary>
    public string? PackOf(Guid customerId, CatalogKey key) =>
        _standardSet.Contains(key) ? null : _holders[key].FirstOrDefault(x => x.CustomerIds.Contains(customerId))?.Name;

    /// <summary>The customers that should have the item, when that is not everyone: those given a pack that holds it. Null for a standard item and for one in no pack.</summary>
    public IReadOnlySet<Guid>? OnlyFor(CatalogKey key) =>
        _standardSet.Contains(key) || !_holders.Contains(key) ? null : _holders[key].SelectMany(x => x.CustomerIds).ToHashSet();

    /// <summary>What each customer should have and lacks. A customer with nothing at all lacks everything it should have.</summary>
    public IReadOnlyDictionary<Guid, List<CatalogKey>> Missing(IReadOnlyCollection<CustomerItem> items, IReadOnlyCollection<Guid> customerIds)
    {
        var has = items.GroupBy(x => x.CustomerId).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToHashSet());
        return customerIds.ToDictionary(
            id => id,
            id => has.TryGetValue(id, out var keys) ? Of(id).Where(x => !keys.Contains(x)).ToList() : [.. Of(id)]);
    }

    /// <summary>
    /// What each customer should have and lacks, environment by environment. What a customer should have, it
    /// should have in each environment it is in: a report that is in production and not in UAT is missing in UAT.
    /// </summary>
    /// <param name="seats">Every customer's place in every environment it is in. A customer with no workspace has one place, in no environment.</param>
    public IReadOnlyDictionary<Guid, List<MissingItem>> MissingIn(IReadOnlyCollection<CustomerItem> items, IReadOnlyCollection<Seat> seats)
    {
        static string? Name(string? environment) => environment?.ToLowerInvariant();
        var has = items.GroupBy(x => (x.CustomerId, Environment: Name(x.Environment))).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToHashSet());

        return seats.GroupBy(x => x.CustomerId).ToDictionary(
            g => g.Key,
            g => g.SelectMany(seat =>
            {
                var keys = has.GetValueOrDefault((seat.CustomerId, Name(seat.Environment)));
                return Of(seat.CustomerId).Where(x => keys is null || !keys.Contains(x)).Select(x => new MissingItem(x, seat.Environment));
            }).ToList());
    }

    /// <summary>
    /// What each customer has from a pack it was not given. An item that is standard, or in one of the customer's own
    /// packs, belongs there; an item in no pack at all is the customer's own business.
    /// </summary>
    public IReadOnlyDictionary<Guid, List<UngivenItem>> Ungiven(IReadOnlyCollection<CustomerItem> items)
    {
        if (_packs.Count == 0) return new Dictionary<Guid, List<UngivenItem>>();

        return items
            .Where(x => !_standardSet.Contains(x.Key) && _holders.Contains(x.Key) && !_holders[x.Key].Any(p => p.CustomerIds.Contains(x.CustomerId)))
            .GroupBy(x => x.CustomerId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Key).Distinct().OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(key => new UngivenItem(key, [.. _holders[key].Select(p => p.Name).Order(StringComparer.OrdinalIgnoreCase)])).ToList());
    }
}

/// <param name="Items">Reports and models that the same customers have.</param>
/// <param name="CustomerIds">The customers that have at least half of them.</param>
public sealed record PackSuggestion(IReadOnlyList<CatalogKey> Items, IReadOnlyList<Guid> CustomerIds);

/// <summary>
/// Finds what looks like a pack in what customers already have: several items, in no pack and not standard,
/// that mostly the same customers hold. Nothing is made of it until an operator names it.
/// </summary>
public static class PackSuggestions
{
    /// <summary>Two items go together when the customers that have both are at least this share of those that have either.</summary>
    public const double SameCustomersShare = 0.6;

    /// <summary>A report and the model behind it are one thing, so it takes two reports to look like a pack.</summary>
    public const int MinimumReports = 2;
    public const int MinimumCustomers = 2;
    public const int Most = 5;

    public static IReadOnlyList<PackSuggestion> Find(CatalogResult catalog, IReadOnlyCollection<CustomerItem> items, IReadOnlyList<PackFact> packs)
    {
        var packed = packs.SelectMany(x => x.Items).ToHashSet();
        var holders = items.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Select(x => x.CustomerId).ToHashSet());

        // Largest first, so a group forms around the item most customers have and the rest join it.
        var loose = catalog.Entries
            .Where(x => !x.IsStandard && !packed.Contains(x.Key) && x.Customers >= MinimumCustomers)
            .OrderByDescending(x => x.Customers).ThenBy(x => x.Key.Kind).ThenBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Key).ToList();

        var groups = new List<(HashSet<Guid> Seed, List<CatalogKey> Items)>();
        foreach (var key in loose)
        {
            var mine = holders[key];
            var home = groups.FirstOrDefault(g => Alike(g.Seed, mine));
            if (home.Items is null) groups.Add((mine, [key]));
            else home.Items.Add(key);
        }

        return [.. groups
            .Where(x => x.Items.Count(i => i.Kind != CatalogKind.SemanticModel) >= MinimumReports)
            .Select(x =>
            {
                // A customer that has most of the group has the pack, even where a report or two is missing.
                var customers = x.Items.SelectMany(i => holders[i]).GroupBy(id => id)
                    .Where(g => g.Count() * 2 >= x.Items.Count).Select(g => g.Key).Order().ToList();
                return new PackSuggestion(
                    [.. x.Items.OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)], customers);
            })
            .Where(x => x.CustomerIds.Count >= MinimumCustomers)
            .OrderByDescending(x => x.Items.Count * x.CustomerIds.Count)
            .Take(Most)];
    }

    private static bool Alike(HashSet<Guid> a, HashSet<Guid> b)
    {
        var both = a.Count(b.Contains);
        return both > 0 && (double)both / (a.Count + b.Count - both) >= SameCustomersShare;
    }
}
