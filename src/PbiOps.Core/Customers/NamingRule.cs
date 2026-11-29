namespace PbiOps.Core.Customers;

/// <summary>What a workspace name starts with, and which environment that start stands for.</summary>
public sealed class NamingPrefix
{
    public NamingPrefix(string text, string? environment)
    {
        Text = text;
        Environment = string.IsNullOrWhiteSpace(environment) ? null : environment.Trim();
    }

    /// <summary>The literal start of the name, including its trailing separator, for example "ACME-PROD-".</summary>
    public string Text { get; private set; }

    /// <summary>For example "PROD". Null when the start says nothing about the environment.</summary>
    public string? Environment { get; private set; }
}

/// <summary>Which customer a workspace belongs to, as read from its name.</summary>
/// <param name="Key">The customer's name in lower case, so two spellings are one customer.</param>
public sealed record NameMatch(string Key, string DisplayName, string? Environment);

/// <summary>
/// How workspace names map to customers: a name is a known start, then the
/// customer. A customer has one workspace in each environment.
/// It is deliberately this simple so an operator can read it and change it.
/// </summary>
public sealed class NamingRule
{
    private readonly List<NamingPrefix> _prefixes = [];

    public NamingRule(IEnumerable<NamingPrefix> prefixes)
    {
        // Longest first, so "ACME-PROD-EU-" wins over "ACME-PROD-" when both are listed.
        _prefixes.AddRange(prefixes.Where(x => x.Text.Length > 0).DistinctBy(x => x.Text.ToLowerInvariant()).OrderByDescending(x => x.Text.Length));
    }

    private NamingRule() { }

    /// <summary>Empty means every name is taken whole.</summary>
    public IReadOnlyList<NamingPrefix> Prefixes => _prefixes;

    /// <summary>Reads a workspace name. Null when the name does not follow the rule.</summary>
    public NameMatch? Match(string workspaceName)
    {
        var name = workspaceName.Trim();
        string? environment = null;

        if (_prefixes.Count > 0)
        {
            var prefix = _prefixes.FirstOrDefault(x => name.StartsWith(x.Text, StringComparison.OrdinalIgnoreCase));
            if (prefix is null) return null;
            name = name[prefix.Text.Length..];
            environment = prefix.Environment;
        }

        name = name.Trim();
        return name.Length == 0 ? null : new NameMatch(name.ToLowerInvariant(), name, environment);
    }
}

/// <summary>Works out a naming rule from the workspace names alone. The result is a proposal for the operator to confirm.</summary>
public static class NamingRuleInference
{
    private static readonly char[] Separators = ['-', '_', ' ', '.'];

    private static readonly HashSet<string> EnvironmentWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "prod", "production", "prd", "live", "uat", "test", "tst", "qa", "dev", "development", "staging", "stage", "stg", "sandbox", "demo", "preprod",
    };

    public static NamingRule Infer(IReadOnlyCollection<string> workspaceNames)
    {
        var names = workspaceNames.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count < 2) return new NamingRule([]);

        // The separator is whichever of the usual ones appears in the most names.
        var separator = Separators.MaxBy(s => names.Count(n => n.Contains(s)));
        if (names.Count(n => n.Contains(separator)) < names.Count / 2) return new NamingRule([]);

        return new NamingRule(InferPrefixes(names, separator));
    }

    /// <summary>
    /// A start is the leading words that many workspaces share. One more word is taken as long as the
    /// starts stay few: "ACME-PROD-" is a start, "ACME-PROD-AlderLogistics-" is a customer.
    /// </summary>
    private static List<NamingPrefix> InferPrefixes(List<string> names, char separator)
    {
        var allowed = Math.Max(4, names.Count / 25);
        List<string> chosen = [];

        for (var words = 1; words <= 4; words++)
        {
            var starts = names
                .Select(n => n.Split(separator))
                .Where(parts => parts.Length > words)
                .GroupBy(parts => string.Join(separator, parts.Take(words)) + separator, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= 2)
                .ToList();

            var covered = starts.Sum(g => g.Count());
            if (starts.Count == 0 || starts.Count > allowed || covered < names.Count * 0.8) break;
            chosen = [.. starts.Select(g => g.First()).Select(parts => string.Join(separator, parts.Take(words)) + separator)];
        }

        return [.. chosen.Select(text => new NamingPrefix(text, text.Split(separator).LastOrDefault(EnvironmentWords.Contains)))];
    }
}
