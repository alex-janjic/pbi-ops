namespace PbiOps.Core.Customers;

/// <summary>
/// The order environments come in, from where a release is tried first to where it ends up: the path a
/// release is promoted along. An operator can state it; until then it is read off the names.
/// </summary>
public static class EnvironmentOrder
{
    public const int MaximumEnvironments = 20;
    public const int MaximumNameLength = 100;

    /// <summary>Where a name usually sits on the way to production. A name nobody knows goes just before production.</summary>
    private static int Usual(string name) => name.Trim().ToLowerInvariant() switch
    {
        "dev" or "development" or "sandbox" or "local" => 0,
        "test" or "tst" or "qa" or "sit" or "int" or "integration" => 1,
        "uat" or "staging" or "stage" or "stg" or "preprod" or "pre-prod" or "acceptance" or "demo" => 2,
        "prod" or "production" or "prd" or "live" => 4,
        _ => 3,
    };

    /// <summary>
    /// The environments there are, in order. Those the operator put in order come first, as stated; any
    /// the operator did not mention follow in their usual place.
    /// </summary>
    public static IReadOnlyList<string> Sort(IEnumerable<string?> names, IReadOnlyList<string>? stated = null)
    {
        var present = names.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = (stated ?? []).Select(x => present.FirstOrDefault(p => string.Equals(p, x, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x is not null).Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rest = present.Where(x => !known.Contains(x, StringComparer.OrdinalIgnoreCase)).OrderBy(Usual).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

        // Stated or not, an environment the operator left out is put where it usually goes among the others.
        if (known.Count == 0) return rest;
        var order = known.ToList();
        foreach (var name in rest)
        {
            var at = order.FindIndex(x => Usual(x) > Usual(name));
            order.Insert(at < 0 ? order.Count : at, name);
        }

        return order;
    }

    /// <summary>The environment that comes before this one. Null for the first, and for one that is not in the order.</summary>
    public static string? Before(IReadOnlyList<string> order, string? environment)
    {
        var at = environment is null ? -1 : order.ToList().FindIndex(x => string.Equals(x, environment, StringComparison.OrdinalIgnoreCase));
        return at > 0 ? order[at - 1] : null;
    }

    /// <summary>The environment that comes after this one. Null for the last, and for one that is not in the order.</summary>
    public static string? After(IReadOnlyList<string> order, string? environment)
    {
        var at = environment is null ? -1 : order.ToList().FindIndex(x => string.Equals(x, environment, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at < order.Count - 1 ? order[at + 1] : null;
    }
}
