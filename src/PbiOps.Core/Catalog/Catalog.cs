namespace PbiOps.Core.Catalog;

public enum CatalogKind
{
    PaginatedReport,
    PowerBiReport,
    SemanticModel,
}

/// <summary>What identifies a standard item across customers: its name and what kind of thing it is.</summary>
public readonly record struct CatalogKey(string Name, CatalogKind Kind);

/// <summary>One item in one customer's workspace.</summary>
/// <param name="ChangedOn">The day it was last changed, for reports. Null when not known.</param>
/// <param name="Environment">The environment that workspace is in. Null when the naming rule names none.</param>
public sealed record CustomerItem(Guid CustomerId, CatalogKey Key, DateOnly? ChangedOn, string? Environment = null);

/// <summary>A customer's place in one environment: its workspace there. A customer in UAT and in production has two.</summary>
public readonly record struct Seat(Guid CustomerId, string? Environment);

/// <summary>Something a customer should have and lacks, and in which environment.</summary>
public sealed record MissingItem(CatalogKey Key, string? Environment);

/// <summary>An operator's ruling on an item, which overrides what the numbers suggest.</summary>
public sealed class CatalogDecision
{
    public Guid ConnectionId { get; private set; }

    public string Name { get; private set; } = "";

    public CatalogKind Kind { get; private set; }

    /// <summary>True: every customer should have it. False: it is not part of the standard set.</summary>
    public bool IsStandard { get; private set; }

    public DateTimeOffset DecidedAt { get; private set; }

    private CatalogDecision() { }

    public static CatalogDecision Create(Guid connectionId, CatalogKey key, bool isStandard, DateTimeOffset now) =>
        new() { ConnectionId = connectionId, Name = key.Name, Kind = key.Kind, IsStandard = isStandard, DecidedAt = now };

    public void Decide(bool isStandard, DateTimeOffset now)
    {
        IsStandard = isStandard;
        DecidedAt = now;
    }
}

/// <param name="Customers">How many customers have it. None for a report known only through an uploaded release.</param>
/// <param name="IsStandard">Whether every customer is expected to have it.</param>
/// <param name="Decided">True when an operator ruled on it; false when PBI-Ops inferred it from coverage.</param>
/// <param name="DistinctDays">On how many different days the copies were last changed. One means everyone is on the same copy, as far as dates can tell.</param>
/// <param name="CommonDay">The day most copies were last changed, and how many copies that is.</param>
public sealed record CatalogEntry(
    CatalogKey Key,
    int Customers,
    double Coverage,
    bool IsStandard,
    bool Decided,
    int DistinctDays,
    DateOnly? CommonDay,
    int CommonDayCustomers);

/// <param name="PopulatedCustomers">Customers with at least one item; coverage is measured against these.</param>
public sealed record CatalogResult(int PopulatedCustomers, IReadOnlyList<CatalogEntry> Entries)
{
    public IEnumerable<CatalogKey> Standard => Entries.Where(x => x.IsStandard).Select(x => x.Key);
}

/// <summary>
/// Works out the standard set from what customers actually have: an item most
/// customers have is taken to be standard, so the few that lack it stand out.
/// An operator's decision on an item always wins over the numbers.
///
/// A report no customer has is part of the catalog once a release of it is
/// uploaded. The numbers say nothing about it, so it is standard only when an
/// operator rules that it is. That is how a standard set is declared before the
/// first customer exists.
///
/// An item in a pack is for the customers given that pack, so however many
/// customers have it, the numbers no longer make it standard. A ruling still does.
/// </summary>
public static class CatalogInference
{
    /// <summary>An item is taken as standard when at least this share of populated customers has it.</summary>
    public const double StandardShare = 0.5;

    /// <param name="uploaded">Items a release has been uploaded for, whether or not a customer has them.</param>
    /// <param name="packed">Items that are in a pack.</param>
    public static CatalogResult Infer(
        IReadOnlyCollection<CustomerItem> items, IReadOnlyDictionary<CatalogKey, bool> decisions, IReadOnlyCollection<CatalogKey>? uploaded = null,
        IReadOnlyCollection<CatalogKey>? packed = null)
    {
        var inPack = (packed ?? []).ToHashSet();

        // A customer with nothing at all is not evidence that an item is optional: it has not been set up.
        var populated = items.Select(x => x.CustomerId).Distinct().Count();

        var entries = items
            .GroupBy(x => x.Key)
            .Select(group =>
            {
                var customers = group.Select(x => x.CustomerId).Distinct().Count();
                var coverage = populated == 0 ? 0 : (double)customers / populated;
                var days = group.Where(x => x.ChangedOn is not null).GroupBy(x => x.ChangedOn!.Value)
                    .Select(g => (Day: g.Key, Count: g.Select(x => x.CustomerId).Distinct().Count()))
                    .OrderByDescending(x => x.Count).ThenByDescending(x => x.Day).ToList();
                var decided = decisions.TryGetValue(group.Key, out var isStandard);

                return new CatalogEntry(
                    group.Key, customers, coverage,
                    decided ? isStandard : !inPack.Contains(group.Key) && coverage >= StandardShare,
                    decided, days.Count, days.Count > 0 ? days[0].Day : null, days.Count > 0 ? days[0].Count : 0);
            })
            .ToList();

        // Nobody has these yet, so there is no coverage to go by: only a ruling makes one standard.
        var held = entries.Select(x => x.Key).ToHashSet();
        entries.AddRange((uploaded ?? []).Concat(inPack).Distinct().Where(x => !held.Contains(x)).Select(key => new CatalogEntry(
            key, 0, 0, decisions.TryGetValue(key, out var isStandard) && isStandard, decisions.ContainsKey(key), 0, null, 0)));

        return new CatalogResult(populated,
            [.. entries.OrderBy(x => x.Key.Kind).ThenByDescending(x => x.Customers).ThenBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)]);
    }
}
