using PbiOps.Core.Catalog;
using PbiOps.Core.Customers;

namespace PbiOps.Core.Changes;

/// <summary>That a plan published a release into a workspace, as the plan's own record shows.</summary>
/// <param name="Replaced">True when the workspace had the item already, so something was overwritten.</param>
public sealed record Publication(
    Guid PlanId, PlanKind PlanKind, int Ordinal, Guid WorkspaceId, CatalogKey Key, Guid ReleaseId, string Version, bool Replaced, DateTimeOffset At);

/// <summary>
/// What PBI-Ops knows about which release is where. It knows only what its own plans published:
/// a report published by hand, in Power BI or by another tool, is not in this record.
/// </summary>
public static class Publications
{
    /// <summary>The last release a plan published of this item into this workspace. Null when no plan ever did.</summary>
    public static Publication? Latest(IEnumerable<Publication> all, Guid workspaceId, CatalogKey key) =>
        all.Where(x => x.WorkspaceId == workspaceId && x.Key == key).OrderBy(x => x.At).ThenBy(x => x.Ordinal).LastOrDefault();

    /// <summary>What a plan had published there before this publication. Null when this was the first a plan made.</summary>
    public static Publication? Before(IEnumerable<Publication> all, Publication one) =>
        all.Where(x => x.WorkspaceId == one.WorkspaceId && x.Key == one.Key && x != one && (x.At < one.At || (x.At == one.At && x.Ordinal < one.Ordinal)))
            .OrderBy(x => x.At).ThenBy(x => x.Ordinal).LastOrDefault();

    /// <summary>The workspaces whose last publication of an item is this release.</summary>
    public static IReadOnlyList<Publication> On(IReadOnlyList<Publication> all, Guid releaseId) =>
        [.. all.GroupBy(x => (x.WorkspaceId, x.Key)).Select(g => g.OrderBy(x => x.At).ThenBy(x => x.Ordinal).Last()).Where(x => x.ReleaseId == releaseId)];
}

public enum CheckStatus
{
    /// <summary>Looked at, and nothing stands in the way.</summary>
    Ok,

    /// <summary>Worth reading before rolling out. It may be fine.</summary>
    Warning,

    /// <summary>Something will not work as it is.</summary>
    Problem,
}

/// <summary>One thing looked at before a release goes out.</summary>
/// <param name="Code">Which check it is, for other systems.</param>
/// <param name="Title">What was looked at.</param>
/// <param name="Text">What was found, in a sentence or two.</param>
public sealed record ReleaseCheck(string Code, CheckStatus Status, string Title, string Text);

/// <summary>A release of the same item, to compare files with.</summary>
public sealed record SiblingRelease(Guid Id, string Version, string Sha256, DateTimeOffset UploadedAt);

/// <summary>
/// Looks at a release before it is rolled out, using only what is already known: the file itself and
/// the last import. Nothing is asked of Power BI and nothing is rendered, so a check that passes says the pieces fit, not that the report shows the right numbers. A check never blocks a rollout.
/// </summary>
public static class ReleaseChecks
{
    public const string Readable = "readable";
    public const string SameFile = "same-file";
    public const string Callers = "callers";
    public const string Subreports = "subreports";
    public const string Connection = "connection";
    public const string DataSources = "data-sources";
    public const string Promotion = "promotion";

    /// <param name="previous">The release before this one, read the same way. Null when this is the first.</param>
    /// <param name="previousVersion">What that release is called.</param>
    /// <param name="siblings">The other releases of the same item.</param>
    /// <param name="environment">The environment it is about to go to. Null to look at every environment at once.</param>
    public static IReadOnlyList<ReleaseCheck> Run(
        PlanningFacts facts, Release release, ReleaseFacts contents, ReleaseFacts? previous, string? previousVersion,
        IReadOnlyList<SiblingRelease> siblings, string? environment = null)
    {
        var checks = new List<ReleaseCheck>();
        var key = new CatalogKey(release.Name, release.Kind);
        static string Count(int count, string one, string many) => OnboardingPlanner.Count(count, one, many);

        environment = facts.Environments.FirstOrDefault(x => string.Equals(x, environment, StringComparison.OrdinalIgnoreCase));
        if (Promoted(facts, release, environment) is { } promotion) checks.Add(promotion);

        if (siblings.FirstOrDefault(x => x.Id != release.Id && string.Equals(x.Sha256, release.Sha256, StringComparison.OrdinalIgnoreCase)) is { } twin)
        {
            checks.Add(new(SameFile, CheckStatus.Warning, "The file",
                $"This is the same file as release {twin.Version}. Rolling it out replaces a report with an identical one."));
        }

        if (!contents.Readable)
        {
            checks.Add(new(Readable, CheckStatus.Warning, "Reading the file",
                $"{contents.Unreadable} Nothing in it could be checked. It can still be rolled out."));
            return checks;
        }

        // Who would get it: the customers that have it, and those that should. A customer in several
        // environments is looked at in each, and named with the environment so it can be told which.
        var itemsByWorkspace = facts.Items.ToLookup(x => x.WorkspaceId);
        var standard = facts.Standard.Contains(key);
        var given = facts.Expected.OnlyFor(key);
        var receivers = facts.Customers
            .SelectMany(customer => facts.MainsOf(customer.Id)
                .Where(main => environment is null || string.Equals(main.Environment, environment, StringComparison.OrdinalIgnoreCase))
                .Select(main => (
                    customer.Id, Main: main,
                    Name: facts.SeveralEnvironments && environment is null && main.Environment is not null ? $"{customer.Name} ({main.Environment})" : customer.Name)))
            .Where(x => standard || (given?.Contains(x.Id) ?? false) || itemsByWorkspace[x.Main.Id].Any(i => i.Name == key.Name && i.Kind == key.Kind))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();

        if (release.Kind == CatalogKind.PaginatedReport)
        {
            if (previous is { Readable: true } && CallersFit(contents, previous, previousVersion ?? "the one before") is { } callers) checks.Add(callers);

            if (contents.Subreports.Count > 0)
            {
                var lacking = contents.Subreports
                    .Select(name => (Name: name, Customers: receivers.Where(c => !itemsByWorkspace[c.Main.Id].Any(i => i.Kind == CatalogKind.PaginatedReport
                        && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))).Select(c => c.Name).ToList()))
                    .Where(x => x.Customers.Count > 0).ToList();
                checks.Add(lacking.Count == 0
                    ? new(Subreports, CheckStatus.Ok, "Subreports",
                        $"It uses {Count(contents.Subreports.Count, "subreport", "subreports")} ({OnboardingPlanner.Listed(contents.Subreports)}), and every customer that would get it has {(contents.Subreports.Count == 1 ? "it" : "them")}.")
                    : new(Subreports, CheckStatus.Problem, "Subreports", string.Join(" ", lacking.Select(x =>
                        $"It uses the subreport {x.Name}, which {Count(x.Customers.Count, "customer that would get it does", "customers that would get it do")} not have: {OnboardingPlanner.Listed(x.Customers)}."))
                        + " A subreport has to be in the same workspace, so roll it out there first."));
            }

            if (contents.DataSources.Count > 1)
            {
                checks.Add(new(DataSources, CheckStatus.Warning, "Data sources",
                    $"It has {contents.DataSources.Count} data sources: {OnboardingPlanner.Listed([.. contents.DataSources.Select(x => x.Name)])}. "
                    + "A plan points a report at one of the customer's connections, so look at the first customer before the rest follow."));
            }
        }

        // An interactive report brings its semantic model, and it is the model that reads the data.
        var reads = release.Kind == CatalogKind.PowerBiReport ? CatalogKind.SemanticModel : CatalogKind.PaginatedReport;
        var chooser = new ConnectionChooser(facts);
        var unbound = receivers.Where(x => chooser.For(x.Id, reads, x.Main) is null).Select(x => x.Name).ToList();
        checks.Add(receivers.Count == 0
            ? new(Connection, CheckStatus.Ok, "Connections", "No customer has this report or is expected to, so there is nothing to point at a connection yet.")
            : unbound.Count == 0
                ? new(Connection, CheckStatus.Ok, "Connections",
                    $"For {(receivers.Count == 1 ? "the 1 customer" : $"each of the {receivers.Count:N0} customers")} that would get it, the connection to point it at is known.")
                : new(Connection, CheckStatus.Warning, "Connections",
                    $"For {Count(unbound.Count, "customer", "customers")} it cannot be told which connection it reads through, so it would be published without being pointed at one and show no data: {OnboardingPlanner.Listed(unbound)}."));

        return checks;
    }

    /// <summary>
    /// Whether the release has been where it should go first. A release is tried in the environment before, so
    /// that what breaks, breaks there. Null when there is no environment before the one it is going to.
    /// </summary>
    private static ReleaseCheck? Promoted(PlanningFacts facts, Release release, string? environment)
    {
        if (EnvironmentOrder.Before(facts.Environments, environment) is not { } before) return null;

        var workspaces = facts.Workspaces.ToDictionary(x => x.Id);
        var there = Publications.On(facts.Publications ?? [], release.Id)
            .Where(x => workspaces.TryGetValue(x.WorkspaceId, out var workspace) && string.Equals(workspace.Environment, before, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return there.Count == 0
            ? new(Promotion, CheckStatus.Warning, "Where it has been",
                $"No plan has published this release in {before}, which comes before {environment}. Rolling it out in {before} first shows what it does before it reaches {environment}.")
            : new(Promotion, CheckStatus.Ok, "Where it has been",
                $"A plan published this release to {OnboardingPlanner.Count(there.Count, "customer", "customers")} in {before}, which comes before {environment}.");
    }

    /// <summary>What another system that fitted the release before has to change. Null when the parameters did not change.</summary>
    private static ReleaseCheck? CallersFit(ReleaseFacts contents, ReleaseFacts previous, string previousVersion)
    {
        var parameters = ReleaseDiff.Between(previous, contents).Where(x => x.Area == "parameter").ToList();
        if (parameters.Count == 0) return null;

        var follow = parameters.Where(x => x.NeedsFollowing).ToList();
        return follow.Count == 0
            ? new(Callers, CheckStatus.Ok, "Whoever sends parameters",
                $"Its parameters changed since release {previousVersion}, in ways that ask nothing new of a system that exports this report.")
            : new(Callers, CheckStatus.Warning, "Whoever sends parameters",
                $"A system that exports this report through the host API, sending what release {previousVersion} took, has to change with it. "
                + string.Join(" ", follow.Select(x => x.Text)));
    }
}
