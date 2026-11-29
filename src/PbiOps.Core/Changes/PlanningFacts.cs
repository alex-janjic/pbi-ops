using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Connections;
using PbiOps.Core.Customers;
using PbiOps.Core.Findings;

namespace PbiOps.Core.Changes;

/* What the planners look at. Plain facts read from the last import; a planner never calls Power BI. */

public sealed record PlanCustomer(Guid Id, string Key, string Name);

public sealed record PlanCapacity(Guid Id, string Name);

public sealed record PlanGateway(Guid Id, string Name);

/// <param name="Environment">The environment its name says it is in, for example "UAT". Null when the naming rule names none.</param>
public sealed record PlanWorkspace(Guid Id, string Name, Guid CapacityId, Guid? CustomerId, string? Environment = null);

/// <summary>A report or a semantic model in a workspace.</summary>
public sealed record PlanItem(Guid Id, Guid WorkspaceId, string Name, CatalogKind Kind);

/// <param name="CustomerIds">The customers it serves; none when it could not be matched.</param>
/// <param name="NamePattern">What follows the workspace name in its name, for example "-Warehouse".</param>
public sealed record PlanConnection(
    Guid Id, string Name, string Type, Guid? GatewayId, string? Path, string? CredentialType,
    IReadOnlyList<Guid> CustomerIds, string? NamePattern);

/// <summary>Which data source a semantic model reads from.</summary>
public sealed record PlanModelSource(Guid ModelId, Guid DatasourceId);

/// <summary>The newest uploaded release of a standard item.</summary>
public sealed record PlanRelease(Guid Id, CatalogKey Key, string Version);

/// <param name="Access">Who has access to each workspace.</param>
/// <param name="UsualAccess">The grants most workspaces share.</param>
/// <param name="Standard">The standard items every customer is expected to have.</param>
/// <param name="Releases">The newest release of each item that has one.</param>
/// <param name="OpenFindings">Findings that have not been dismissed.</param>
/// <param name="Binding">Which connections items read through, where the operator has ruled.</param>
/// <param name="DeclaredTemplates">How connections are made, where the operator wrote it down.</param>
/// <param name="Packs">The packs, with what is in each and which customers were given it.</param>
/// <param name="Publications">Every release a plan published, oldest first: what PBI-Ops itself put where.</param>
/// <param name="EnvironmentOrder">The order of the environments as the operator stated it. Null or empty to read it off their names.</param>
public sealed record PlanningFacts(
    IReadOnlyList<PlanCustomer> Customers,
    NamingRule? NamingRule,
    IReadOnlyList<PlanCapacity> Capacities,
    IReadOnlyList<PlanGateway> Gateways,
    IReadOnlyList<PlanWorkspace> Workspaces,
    IReadOnlyList<PlanItem> Items,
    IReadOnlyList<PlanConnection> Connections,
    IReadOnlyList<PlanModelSource> ModelSources,
    IReadOnlyDictionary<Guid, IReadOnlyList<Grant>> Access,
    IReadOnlyList<Grant> UsualAccess,
    IReadOnlyList<CatalogKey> Standard,
    IReadOnlyDictionary<CatalogKey, PlanRelease> Releases,
    IReadOnlyList<Finding> OpenFindings,
    BindingRule? Binding = null,
    IReadOnlyList<ConnectionTemplate>? DeclaredTemplates = null,
    IReadOnlyList<PackFact>? Packs = null,
    IReadOnlyList<Publication>? Publications = null,
    IReadOnlyList<string>? EnvironmentOrder = null)
{
    private (object Workspaces, object? Order, IReadOnlyList<string> Value)? _environments;

    /// <summary>
    /// The environments customers have a workspace in, from where a release is tried first to where it
    /// ends up. Empty when the naming rule names none: the fleet is then one environment without a name.
    /// </summary>
    public IReadOnlyList<string> Environments
    {
        get
        {
            if (_environments is not { } kept || !ReferenceEquals(kept.Workspaces, Workspaces) || !ReferenceEquals(kept.Order, EnvironmentOrder))
            {
                _environments = kept = (Workspaces, EnvironmentOrder, global::PbiOps.Core.Customers.EnvironmentOrder.Sort(
                    Workspaces.Where(x => x.CustomerId is not null).Select(x => x.Environment), EnvironmentOrder));
            }

            return kept.Value;
        }
    }

    /// <summary>True when customers live in more than one environment, so a change has to say which it is for.</summary>
    public bool SeveralEnvironments => Environments.Count > 1;

    private static bool In(PlanWorkspace workspace, string? environment) =>
        environment is null || string.Equals(workspace.Environment, environment, StringComparison.OrdinalIgnoreCase);

    private int Place(PlanWorkspace workspace) =>
        workspace.Environment is null ? -1 : Environments.ToList().FindIndex(x => string.Equals(x, workspace.Environment, StringComparison.OrdinalIgnoreCase));

    /// <summary>Each customer's workspace in an environment. With no environment named: each customer's first, in the order of the environments.</summary>
    public IReadOnlyDictionary<Guid, PlanWorkspace> Mains(string? environment = null) =>
        Workspaces.Where(x => x.CustomerId is not null && In(x, environment))
            .GroupBy(x => x.CustomerId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(Place).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).First());

    /// <summary>A customer's workspaces, one for each environment it is in, in the order of the environments.</summary>
    public IReadOnlyList<PlanWorkspace> MainsOf(Guid customerId) =>
        [.. Workspaces.Where(x => x.CustomerId == customerId)
            .GroupBy(x => x.Environment?.ToLowerInvariant())
            .Select(g => g.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).First())
            .OrderBy(Place).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>A customer's workspace in an environment. Null when it has none there.</summary>
    public PlanWorkspace? Main(Guid customerId, string? environment) =>
        MainsOf(customerId).FirstOrDefault(x => In(x, environment));

    // What is worked out from the facts is kept, but only for the facts it was worked out from: a copy made
    // with "with" carries these fields along, and must not answer for the facts it replaced.
    private (object Standard, object? Packs, Expectations Value)? _expected;

    /// <summary>What each customer should have: the standard set, and the items of the packs it was given.</summary>
    public Expectations Expected
    {
        get
        {
            if (_expected is not { } kept || !ReferenceEquals(kept.Standard, Standard) || !ReferenceEquals(kept.Packs, Packs))
            {
                _expected = kept = (Standard, Packs, new Expectations(Standard, Packs ?? []));
            }

            return kept.Value;
        }
    }

    public string GatewayName(Guid? id) => Gateways.FirstOrDefault(x => x.Id == id)?.Name ?? "an unnamed gateway";
}

/// <summary>
/// How customers' connections are made: the ending of the name, the type, the
/// gateway and the shape of where it points. Learned from the fleet where it
/// has customers with connections, or written down by the operator.
/// </summary>
/// <param name="NamePattern">What follows the workspace's name, for example "-Warehouse".</param>
/// <param name="PathTemplate">Where it points, with "{customer}", "{customer:lower}" or "{customer:upper}" where the customer's name goes, and a blank such as "&lt;database&gt;" for a part that differs for every customer. Null when no common shape was found.</param>
/// <param name="Customers">How many customers have a connection like this.</param>
/// <param name="ModelsUse">How many semantic models read through connections like this.</param>
/// <param name="PrivacyLevel">The privacy level a new connection is given. Null for Power BI's own default.</param>
/// <param name="Declared">True when the operator wrote it down; false when it was learned from the fleet.</param>
public sealed record ConnectionTemplate(
    string NamePattern, string Type, Guid? GatewayId, string? CredentialType, string? PathTemplate, int Customers, int ModelsUse,
    string? PrivacyLevel = null, bool Declared = false)
{
    public string? PathFor(string customer) => PathTemplate?
        .Replace("{customer:lower}", customer.ToLowerInvariant(), StringComparison.Ordinal)
        .Replace("{customer:upper}", customer.ToUpperInvariant(), StringComparison.Ordinal)
        .Replace("{customer}", customer, StringComparison.Ordinal);
}

/// <summary>Which kind of connection semantic models read through and which paginated reports do.</summary>
/// <param name="ModelsDecided">True when the operator ruled on it; false when it was worked out.</param>
public sealed record BindingChoice(ConnectionTemplate? Models, ConnectionTemplate? Paginated, bool ModelsDecided, bool PaginatedDecided)
{
    /// <summary>
    /// The operator's ruling where there is one. Otherwise: semantic models read through the kind of
    /// connection the fleet's models use, as lineage shows. Paginated reports cannot be traced, so
    /// they are only pointed somewhere when exactly one other kind of connection exists. Where the
    /// operator wrote down one way of making connections and there is no other, everything reads through it.
    /// </summary>
    public static BindingChoice Resolve(IReadOnlyList<ConnectionTemplate> templates, BindingRule? rule)
    {
        ConnectionTemplate? Named(string? pattern) => pattern is null
            ? null
            : templates.FirstOrDefault(x => string.Equals(x.NamePattern, pattern, StringComparison.OrdinalIgnoreCase));

        var only = templates is [{ Declared: true } single] ? single : null;
        var decidedModels = Named(rule?.ModelPattern);
        var models = decidedModels ?? templates.FirstOrDefault(x => x.ModelsUse > 0) ?? only;
        var decidedPaginated = Named(rule?.PaginatedPattern);
        var others = templates.Where(x => x != models).ToList();
        return new BindingChoice(models, decidedPaginated ?? (others.Count == 1 ? others[0] : only), decidedModels is not null, decidedPaginated is not null);
    }
}

public static class ConnectionTemplates
{
    /// <summary>A way of making connections is usual when at least this share of customers with named connections has it.</summary>
    public const double UsualShare = 0.5;

    /// <summary>
    /// How connections are made for a customer: what the operator wrote down, and beside it what the
    /// fleet shows. Where both speak of the same ending, the operator's word counts.
    /// </summary>
    public static IReadOnlyList<ConnectionTemplate> For(PlanningFacts facts)
    {
        var learned = Infer(facts);
        if (facts.DeclaredTemplates is not { Count: > 0 } declared) return learned;

        static bool Same(ConnectionTemplate a, ConnectionTemplate b) => string.Equals(a.NamePattern, b.NamePattern, StringComparison.OrdinalIgnoreCase);
        return [.. declared
            .Select(x => learned.FirstOrDefault(l => Same(l, x)) is { } seen ? x with { Customers = seen.Customers, ModelsUse = seen.ModelsUse } : x)
            .Concat(learned.Where(l => !declared.Any(x => Same(l, x))))
            .OrderByDescending(x => x.ModelsUse).ThenBy(x => x.NamePattern, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>What the fleet shows: how most customers' connections are made. Empty while no customer has one.</summary>
    public static IReadOnlyList<ConnectionTemplate> Infer(PlanningFacts facts)
    {
        var names = facts.Customers.ToDictionary(x => x.Id, x => x.Name);
        var named = facts.Connections
            .Where(x => x.NamePattern is not null && x.CustomerIds.Count == 1 && names.ContainsKey(x.CustomerIds[0]))
            .ToList();
        var customers = named.Select(x => x.CustomerIds[0]).Distinct().Count();
        if (customers == 0) return [];

        var modelsBySource = facts.ModelSources.GroupBy(x => x.DatasourceId).ToDictionary(g => g.Key, g => g.Count());

        return [.. named
            .GroupBy(x => (Type: x.Type.ToLowerInvariant(), Pattern: x.NamePattern!.ToLowerInvariant()))
            .Select(group => (Group: group, Customers: group.Select(x => x.CustomerIds[0]).Distinct().Count()))
            .Where(x => (double)x.Customers / customers >= UsualShare)
            .Select(x => new ConnectionTemplate(
                MostCommon(x.Group.Select(c => c.NamePattern!))!,
                MostCommon(x.Group.Select(c => c.Type))!,
                x.Group.GroupBy(c => c.GatewayId).OrderByDescending(g => g.Count()).First().Key,
                MostCommon(x.Group.Select(c => c.CredentialType)),
                PathTemplate(x.Group.Select(c => (c.Path, Customer: names[c.CustomerIds[0]]))),
                x.Customers,
                x.Group.Sum(c => modelsBySource.GetValueOrDefault(c.Id))))
            .OrderByDescending(x => x.ModelsUse).ThenBy(x => x.NamePattern, StringComparer.OrdinalIgnoreCase)];
    }

    private static string? MostCommon(IEnumerable<string?> values) =>
        values.Where(x => x is not null).GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();

    /// <summary>
    /// The shape most paths share once the customer's own name is taken out of each. Where they do not
    /// share one as a whole, the parts they do share are kept and each part that differs from customer
    /// to customer becomes a blank to fill in, written like "&lt;database&gt;".
    /// </summary>
    private static string? PathTemplate(IEnumerable<(string? Path, string Customer)> paths)
    {
        var shapes = paths.Where(x => !string.IsNullOrEmpty(x.Path)).Select(x => Shape(x.Path!, x.Customer)).ToList();
        if (shapes.Count == 0) return null;

        var best = shapes.GroupBy(x => x).OrderByDescending(g => g.Count()).First();
        if ((double)best.Count() / shapes.Count >= UsualShare) return best.Key;

        // Part by part: "server;database" or "key=value;key=value".
        var split = shapes.Select(x => x.Split(';')).ToList();
        var length = split.GroupBy(x => x.Length).OrderByDescending(g => g.Count()).First().Key;
        var same = split.Where(x => x.Length == length).ToList();
        if ((double)same.Count / shapes.Count < UsualShare) return null;

        var parts = new string[length];
        var shared = 0;
        for (var i = 0; i < length; i++)
        {
            var common = same.GroupBy(x => x[i]).OrderByDescending(g => g.Count()).First();
            if ((double)common.Count() / same.Count >= UsualShare)
            {
                parts[i] = common.Key;
                shared++;
                continue;
            }

            var keys = same.Select(x => x[i].IndexOf('=') is var at and > 0 ? x[i][..at] : null).Distinct().ToList();
            parts[i] = keys is [{ } key]
                ? $"{key}=<{key.Trim().ToLowerInvariant()}>"
                : i switch { 0 => "<server>", 1 => "<database>", _ => "<value>" };
        }

        return shared == 0 ? null : string.Join(';', parts);
    }

    /// <summary>The blanks left in a path: parts that differ for every customer and were not filled in.</summary>
    public static IReadOnlyList<string> Blanks(string? path) =>
        path is null ? [] : [.. System.Text.RegularExpressions.Regex.Matches(path, "<[a-z][a-z0-9 _-]*>").Select(x => x.Value).Distinct()];

    private static string Shape(string path, string customer)
    {
        if (customer.Length == 0) return path;

        var shape = path.Replace(customer, "{customer}", StringComparison.Ordinal);
        var lower = customer.ToLowerInvariant();
        var upper = customer.ToUpperInvariant();
        if (lower != customer) shape = shape.Replace(lower, "{customer:lower}", StringComparison.Ordinal);
        if (upper != customer) shape = shape.Replace(upper, "{customer:upper}", StringComparison.Ordinal);
        return shape;
    }
}
