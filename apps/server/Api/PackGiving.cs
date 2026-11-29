using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <summary>
/// Says which packs a customer has, when another system says so by name. A customer is named by its key, its
/// name in lower case, so this works for a customer that is not in Power BI yet: what it bought is often known
/// before it is onboarded.
/// </summary>
internal static class PackGiving
{
    /// <summary>The packs of the names given, in any spelling, and the names that are no pack.</summary>
    public static (List<Pack> Packs, List<string> Unknown) Resolve(IReadOnlyList<Pack> all, IEnumerable<string?> names)
    {
        var packs = new List<Pack>();
        var unknown = new List<string>();
        foreach (var name in names.Select(x => (x ?? "").Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (all.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) is { } pack) packs.Add(pack);
            else unknown.Add(name.Length == 0 ? "(no name)" : name.Length <= 60 ? name : name[..60] + "…");
        }

        return (packs, unknown);
    }

    /// <summary>What a refusal says: the names that are no pack, the first few of them.</summary>
    public static string Refusal(IReadOnlyList<string> unknown) => unknown.Count == 1
        ? $"There is no pack called {unknown[0]}. Nothing was changed."
        : $"There are no packs called {string.Join(", ", unknown.Take(5))}{(unknown.Count > 5 ? $" and {unknown.Count - 5} more" : "")}. Nothing was changed.";

    /// <summary>
    /// Makes each customer named have exactly the packs listed for it. Customers not named keep what they have.
    /// The caller saves.
    /// </summary>
    /// <param name="all">Every pack of the connection: only these are given or taken.</param>
    public static async Task SetAsync(
        FleetDbContext db, IReadOnlyList<Pack> all, IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> packsByCustomerKey, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (packsByCustomerKey.Count == 0) return;

        var packIds = all.Select(x => x.Id).ToList();
        var keys = packsByCustomerKey.Keys.ToList();
        var given = await db.PackAssignments.Where(x => packIds.Contains(x.PackId) && keys.Contains(x.CustomerKey)).ToListAsync(cancellationToken);
        var have = given.ToLookup(x => x.CustomerKey);

        foreach (var (key, wanted) in packsByCustomerKey)
        {
            db.PackAssignments.RemoveRange(have[key].Where(x => !wanted.Contains(x.PackId)));
            db.PackAssignments.AddRange(wanted.Distinct().Where(id => have[key].All(x => x.PackId != id)).Select(id => PackAssignment.Create(id, key, now)));
        }
    }

    /// <summary>The names of the packs each customer has, by customer key.</summary>
    public static async Task<ILookup<string, string>> NamesByCustomerAsync(FleetDbContext db, CancellationToken cancellationToken)
    {
        var names = await db.Packs.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        return (await db.PackAssignments.AsNoTracking().ToListAsync(cancellationToken))
            .Where(x => names.ContainsKey(x.PackId))
            .OrderBy(x => names[x.PackId], StringComparer.OrdinalIgnoreCase)
            .ToLookup(x => x.CustomerKey, x => names[x.PackId]);
    }
}
