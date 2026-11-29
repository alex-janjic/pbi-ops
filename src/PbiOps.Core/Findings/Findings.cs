using System.Globalization;
using PbiOps.Core.Catalog;
using PbiOps.Core.Estate;

namespace PbiOps.Core.Findings;

public enum FindingSeverity
{
    /// <summary>Something is broken for a customer.</summary>
    Critical,

    /// <summary>Something is off, or cannot be told. Look when you can.</summary>
    Warning,

    /// <summary>Worth knowing. It does not affect a customer's health.</summary>
    Info,
}

/// <summary>An operator's "I have seen this, leave it" on one finding.</summary>
public sealed class FindingDismissal
{
    public const int MaximumKeyLength = 200;

    public Guid ConnectionId { get; private set; }

    /// <summary>The finding's <see cref="Finding.Key"/>.</summary>
    public string Key { get; private set; } = "";

    public DateTimeOffset DismissedAt { get; private set; }

    private FindingDismissal() { }

    public static FindingDismissal Create(Guid connectionId, string key, DateTimeOffset now) =>
        new() { ConnectionId = connectionId, Key = key, DismissedAt = now };
}

/// <summary>One thing that needs attention, with what it is about and why.</summary>
/// <param name="Rule">Which rule raised it; one of <see cref="FindingRules"/>'s codes.</param>
/// <param name="SubjectType">"customer", "workspace", "model", "connection", "data-source", "gateway", "expected-customer", "catalog-item", "subscription" or "fleet".</param>
/// <param name="CustomerId">The customer it concerns, when there is exactly one.</param>
/// <param name="Text">The finding in a sentence.</param>
public sealed record Finding(
    string Rule, FindingSeverity Severity, string SubjectType, string SubjectId, string SubjectName, Guid? CustomerId, string Text)
{
    /// <summary>Stable across imports, so a dismissal keeps applying to the same thing.</summary>
    public string Key => $"{Rule}:{SubjectId}";
}

/* What the rules look at. Plain facts, already read from the database. */

public sealed record WorkspaceFact(Guid Id, string Name, Guid? CustomerId, int Reports);

/// <summary>
/// A model and its refresh record. Whether a model refreshes is read from the record alone: Power BI's
/// own "refreshable" flag does not agree with the records on real tenants, so it is not used here.
/// </summary>
/// <param name="RefreshStatus">The last refresh as Power BI reports it. Null when there is no refresh on record.</param>
public sealed record ModelFact(Guid Id, string Name, Guid WorkspaceId, string? RefreshStatus, bool? ScheduleEnabled);

/// <param name="CustomerIds">The customers it serves. Several when their models share it; none when it could not be matched.</param>
/// <param name="NamePattern">What follows the workspace name in its name, for example "-Warehouse". Null when its name starts with no workspace's name.</param>
public sealed record ConnectionFact(Guid Id, string Name, string Type, IReadOnlyList<Guid> CustomerIds, string? NamePattern);

/// <param name="UnseenGatewayId">The gateway it sits on, when that whole gateway is not visible to this sign-in. Null when the gateway is visible, or there is none.</param>
/// <param name="CustomerIds">Customers whose models read from it.</param>
public sealed record UnseenDataSourceFact(Guid Id, Guid? UnseenGatewayId, int Models, IReadOnlyList<Guid> CustomerIds);

public sealed record AccessFact(Guid WorkspaceId, IReadOnlyList<string> Extra, IReadOnlyList<string> Missing);

/// <summary>A Power BI subscription on an imported report, with where it stands today.</summary>
/// <param name="Report">The name of the report it sends.</param>
/// <param name="Owner">Who set it up, by name.</param>
public sealed record SubscriptionFact(
    Guid Id, string Title, Guid ReportId, string Report, bool Paginated, Guid WorkspaceId, string Owner, SubscriptionState State, DateTimeOffset? EndsAt);

/// <param name="RefreshWasRead">False when the last import could not read refresh state.</param>
/// <param name="FailedImportSteps">Parts of the last import that failed or were skipped, with why.</param>
/// <param name="CustomersWithModelData">Customers that have at least one model with lineage, so a connection is expected.</param>
/// <summary>A customer the host product says should exist, by its name in lower case and as written.</summary>
public sealed record ExpectedFact(string Key, string Name);

public sealed record FleetFacts(
    IReadOnlyDictionary<Guid, string> Customers,
    IReadOnlyList<WorkspaceFact> Workspaces,
    IReadOnlyList<ModelFact> Models,
    IReadOnlyDictionary<Guid, List<CatalogKey>> MissingStandard,
    IReadOnlyList<ConnectionFact> Connections,
    IReadOnlyList<UnseenDataSourceFact> UnseenDataSources,
    IReadOnlyList<AccessFact> AccessExceptions,
    IReadOnlySet<Guid> CustomersWithModelData,
    bool RefreshWasRead,
    IReadOnlyList<(string Step, string Detail)> FailedImportSteps)
{
    /// <summary>The customers the host product says should exist. Empty when it has not said, and then nothing is compared.</summary>
    public IReadOnlyList<ExpectedFact> Expected { get; init; } = [];

    /// <summary>For each customer, the pack behind each missing item that is expected of it through a pack. A missing item not listed is a standard one.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<CatalogKey, string>> MissingFromPack { get; init; } =
        new Dictionary<Guid, IReadOnlyDictionary<CatalogKey, string>>();

    /// <summary>Customers that have reports and opened none of them in the last four weeks. Empty until enough of that time was read.</summary>
    public IReadOnlyList<Guid> Inactive { get; init; } = [];

    /// <summary>Standard reports no customer opened in the last four weeks, with how many customers have them. Empty until enough was read.</summary>
    public IReadOnlyList<(CatalogKey Key, int Customers)> Unopened { get; init; } = [];

    /// <summary>Customers whose data is older than promised, now.</summary>
    public IReadOnlyList<Freshness.CustomerFreshness> Stale { get; init; } = [];

    /// <summary>How old, in hours, a customer's data may be.</summary>
    public int PromiseHours { get; init; } = Freshness.FreshnessPromise.DefaultHours;

    /// <summary>Power BI subscriptions on imported reports that send nothing, will soon stop, or whose owner lost access.</summary>
    public IReadOnlyList<SubscriptionFact> Subscriptions { get; init; } = [];

    /// <summary>What each customer has from a pack it was not given.</summary>
    public IReadOnlyDictionary<Guid, List<UngivenItem>> Ungiven { get; init; } = new Dictionary<Guid, List<UngivenItem>>();

    /// <summary>
    /// For each customer, the environments each missing item is missing in, for example "UAT". Filled only
    /// where customers live in more than one environment; with one there is nothing to tell apart.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<CatalogKey, string>> MissingWhere { get; init; } =
        new Dictionary<Guid, IReadOnlyDictionary<CatalogKey, string>>();
}

/// <summary>
/// Every rule that can raise a finding, in one place. A rule looks only at
/// what was imported; it never calls Power BI.
/// </summary>
public static class FindingRules
{
    public const string RefreshFailed = "refresh-failed";
    public const string ScheduleOff = "schedule-off";
    public const string RefreshUnknown = "refresh-unknown";
    public const string NoReports = "no-reports";
    /// <summary>Items a customer should have and lacks: standard ones, and those of the packs it was given.</summary>
    public const string MissingStandard = "missing-standard";
    public const string PackNotGiven = "pack-not-given";
    public const string NoConnection = "no-connection";
    public const string UnseenDataSource = "unseen-data-source";
    public const string UnseenGateway = "unseen-gateway";
    public const string UnusualConnections = "unusual-connections";
    public const string ConnectionWithoutCustomer = "connection-without-customer";
    public const string AccessDiffers = "access-differs";
    public const string WorkspaceUnmatched = "workspace-unmatched";
    public const string ImportStepFailed = "import-step-failed";
    public const string ExpectedMissing = "expected-missing";
    public const string NotExpected = "not-expected";
    public const string NothingOpened = "nothing-opened";
    public const string NeverOpened = "never-opened";
    public const string DataStale = "data-stale";
    public const string SubscriptionOwnerWithoutAccess = "subscription-owner-without-access";
    public const string SubscriptionEnds = "subscription-ends";
    public const string SubscriptionOff = "subscription-off";

    /// <summary>
    /// How much each rule weighs. Critical and Warning decide a customer's health; Info never does.
    /// Info is for what is often a limit of what this sign-in can see, or housekeeping, not a fault.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, FindingSeverity> Severities = new Dictionary<string, FindingSeverity>
    {
        [RefreshFailed] = FindingSeverity.Critical,
        [ScheduleOff] = FindingSeverity.Warning,
        [RefreshUnknown] = FindingSeverity.Warning,
        [NoReports] = FindingSeverity.Warning,
        [MissingStandard] = FindingSeverity.Warning,
        [NoConnection] = FindingSeverity.Warning,
        [AccessDiffers] = FindingSeverity.Warning,
        [ImportStepFailed] = FindingSeverity.Warning,
        [UnseenGateway] = FindingSeverity.Warning,
        [ExpectedMissing] = FindingSeverity.Warning,
        [NotExpected] = FindingSeverity.Info,
        [PackNotGiven] = FindingSeverity.Info,
        [UnseenDataSource] = FindingSeverity.Info,
        [UnusualConnections] = FindingSeverity.Info,
        [ConnectionWithoutCustomer] = FindingSeverity.Info,
        [WorkspaceUnmatched] = FindingSeverity.Info,
        [NothingOpened] = FindingSeverity.Info,
        [NeverOpened] = FindingSeverity.Info,
        [DataStale] = FindingSeverity.Warning,
        [SubscriptionOwnerWithoutAccess] = FindingSeverity.Warning,
        [SubscriptionEnds] = FindingSeverity.Info,
        [SubscriptionOff] = FindingSeverity.Info,
    };

    /// <summary>What each rule is called on screen.</summary>
    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [RefreshFailed] = "Refresh failed",
        [ScheduleOff] = "Refresh schedule switched off",
        [RefreshUnknown] = "Refresh state not read",
        [NoReports] = "No reports",
        [MissingStandard] = "Expected items missing",
        [PackNotGiven] = "Items from a pack it was not given",
        [NoConnection] = "No connection",
        [UnseenDataSource] = "Data source not listed",
        [UnseenGateway] = "Gateway not visible",
        [UnusualConnections] = "Connections named unlike the rest",
        [ConnectionWithoutCustomer] = "Connection without a customer",
        [AccessDiffers] = "Access differs from the usual",
        [WorkspaceUnmatched] = "Workspace matches no customer",
        [ImportStepFailed] = "Part of the last import failed",
        [ExpectedMissing] = "Expected customer not found",
        [NotExpected] = "Customer not on the expected list",
        [NothingOpened] = "Nothing opened in four weeks",
        [NeverOpened] = "Standard report nobody opens",
        [DataStale] = "Data older than promised",
        [SubscriptionOwnerWithoutAccess] = "Subscription owner lost access",
        [SubscriptionEnds] = "Subscription ended or ending",
        [SubscriptionOff] = "Subscription switched off",
    };

    /// <summary>A way of naming connections is unusual when fewer than this share of customers use it.</summary>
    public const double UnusualNamingShare = 0.1;

    /// <summary>Below this many customers with named connections there is too little to learn a pattern from.</summary>
    public const int MinimumCustomersForNaming = 10;

    private static string Models(int count) => count == 1 ? "1 semantic model" : $"{count} semantic models";

    private static string Kind(CatalogKind kind) => kind switch
    {
        CatalogKind.PaginatedReport => "paginated report",
        CatalogKind.PowerBiReport => "report",
        _ => "semantic model",
    };

    public static IReadOnlyList<Finding> Evaluate(FleetFacts facts)
    {
        var findings = new List<Finding>();
        var workspaces = facts.Workspaces.ToDictionary(x => x.Id);
        string Customer(Guid id) => facts.Customers.GetValueOrDefault(id, "a customer");
        void Add(string rule, string type, string id, string name, Guid? customerId, string text) =>
            findings.Add(new Finding(rule, Severities[rule], type, id, name, customerId, text));

        foreach (var (step, detail) in facts.FailedImportSteps)
        {
            Add(ImportStepFailed, "fleet", step, $"Import: {step}", null, detail);
        }

        if (!facts.RefreshWasRead && facts.Models.Count > 0)
        {
            Add(RefreshUnknown, "fleet", "refresh", "Refresh state", null,
                "The last import could not read refresh state, so no model's refresh can be vouched for.");
        }

        // A model with no refresh on record raises nothing: Power BI only keeps a record for models that
        // have refreshed or have a schedule, and a model that reads live never gets one.
        foreach (var model in facts.Models)
        {
            var customerId = workspaces.GetValueOrDefault(model.WorkspaceId)?.CustomerId;
            if (string.Equals(model.RefreshStatus, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                Add(RefreshFailed, "model", model.Id.ToString(), model.Name, customerId, "The last refresh failed.");
            }

            if (model.ScheduleEnabled == false)
            {
                Add(ScheduleOff, "model", model.Id.ToString(), model.Name, customerId, "Its refresh schedule is switched off.");
            }
        }

        // How connections are named is learned from the fleet itself: an ending that hardly any customer
        // shares ("-Backup", an old scheme) is likely a leftover. One connection of a kind is not assumed.
        var named = facts.Connections.Where(x => x.NamePattern is not null && x.CustomerIds.Count == 1).ToList();
        var customersNamed = named.Select(x => x.CustomerIds[0]).Distinct().Count();
        static (string, string) Pattern(ConnectionFact x) => (x.Type.ToLowerInvariant(), x.NamePattern!.ToLowerInvariant());
        var usedBy = named.GroupBy(Pattern).ToDictionary(g => g.Key, g => g.Select(x => x.CustomerIds[0]).Distinct().Count());
        var unusual = customersNamed < MinimumCustomersForNaming
            ? Enumerable.Empty<ConnectionFact>().ToLookup(x => Guid.Empty)
            : named.Where(x => (double)usedBy[Pattern(x)] / customersNamed < UnusualNamingShare).ToLookup(x => x.CustomerIds[0]);

        var workspacesByCustomer = facts.Workspaces.Where(x => x.CustomerId is not null).ToLookup(x => x.CustomerId!.Value);
        var connectionsByCustomer = facts.Connections.SelectMany(x => x.CustomerIds.Select(id => (id, x))).ToLookup(x => x.id, x => x.x);

        foreach (var (customerId, name) in facts.Customers)
        {
            var id = customerId.ToString();
            var mains = workspacesByCustomer[customerId].ToList();
            if (mains.Count > 0 && mains.Sum(x => x.Reports) == 0)
            {
                // An empty workspace lacks every standard item; saying so once, as "no reports", is enough.
                Add(NoReports, "customer", id, name, customerId, "The workspace has no reports. It may not have been fully set up.");
            }
            else if (facts.MissingStandard.GetValueOrDefault(customerId) is { Count: > 0 } missing)
            {
                // A report and the model behind it often share a name; the kind tells them apart. An item that is
                // expected through a pack says which, because that is where to look when it should not be expected.
                var packs = facts.MissingFromPack.GetValueOrDefault(customerId);
                var places = facts.MissingWhere.GetValueOrDefault(customerId);
                string Said(CatalogKey x)
                {
                    var kind = missing.Count(m => m.Name == x.Name) > 1 ? Kind(x.Kind) : null;
                    var pack = packs is not null && packs.TryGetValue(x, out var from) ? $"{from} pack" : null;
                    var place = places is not null && places.TryGetValue(x, out var where) ? $"in {where}" : null;
                    var parts = new[] { kind, pack, place }.Where(part => part is not null).ToList();
                    return parts.Count == 0 ? x.Name : $"{x.Name} ({string.Join(", ", parts)})";
                }

                var names = string.Join(", ", missing.Take(3).Select(Said)) + (missing.Count > 3 ? $" and {missing.Count - 3} more" : "");
                var what = packs is null || !missing.Any(packs.ContainsKey)
                    ? missing.Count == 1 ? "1 standard item is missing" : $"{missing.Count} standard items are missing"
                    : missing.Count == 1 ? "1 item it should have is missing" : $"{missing.Count} items it should have are missing";
                Add(MissingStandard, "customer", id, name, customerId, $"{what}: {names}.");
            }

            if (facts.Ungiven.GetValueOrDefault(customerId) is { Count: > 0 } ungiven)
            {
                var names = string.Join(", ", ungiven.Take(3).Select(x => $"{x.Key.Name} ({string.Join(", ", x.Packs)})"))
                    + (ungiven.Count > 3 ? $" and {ungiven.Count - 3} more" : "");
                Add(PackNotGiven, "customer", id, name, customerId, ungiven.Count == 1
                    ? $"It has 1 item from a pack it was not given: {names}. Give it the pack, or dismiss this if the item is there on purpose."
                    : $"It has {ungiven.Count} items from packs it was not given: {names}. Give it the pack, or dismiss this if they are there on purpose.");
            }

            var own = connectionsByCustomer[customerId].ToList();
            if (own.Count == 0 && facts.CustomersWithModelData.Contains(customerId))
            {
                Add(NoConnection, "customer", id, name, customerId, "Its semantic models read data, but no connection was found for it.");
            }

            if (unusual[customerId].Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } odd)
            {
                var listed = string.Join(", ", odd.Take(4)) + (odd.Count > 4 ? $" and {odd.Count - 4} more" : "");
                Add(UnusualConnections, "customer", id, name, customerId, odd.Count == 1
                    ? $"1 connection is named unlike the rest of the fleet: {listed}. It may be a leftover."
                    : $"{odd.Count} connections are named unlike the rest of the fleet: {listed}. They may be leftovers.");
            }
        }

        // A whole gateway that cannot be seen is one thing to fix, however many connections sit on it.
        foreach (var gateway in facts.UnseenDataSources.Where(x => x.UnseenGatewayId is not null).GroupBy(x => x.UnseenGatewayId!.Value))
        {
            var customers = gateway.SelectMany(x => x.CustomerIds).Distinct().Count();
            var sources = gateway.Count();
            Add(UnseenGateway, "gateway", gateway.Key.ToString(), gateway.Key.ToString(), null,
                $"{Models(gateway.Sum(x => x.Models))} of {(customers == 1 ? "1 customer" : $"{customers} customers")} read through a gateway this sign-in cannot see, "
                + $"so {(sources == 1 ? "the connection" : $"the {sources} connections")} they use on it {(sources == 1 ? "is" : "are")} not listed. Ask for access to that gateway to see them.");
        }

        foreach (var source in facts.UnseenDataSources.Where(x => x.UnseenGatewayId is null))
        {
            var customerId = source.CustomerIds.Count == 1 ? source.CustomerIds[0] : (Guid?)null;
            var who = source.CustomerIds.Count switch { 0 => "", 1 => $" of {Customer(source.CustomerIds[0])}", _ => $" of {source.CustomerIds.Count} customers" };
            Add(UnseenDataSource, "data-source", source.Id.ToString(), customerId is { } one ? Customer(one) : "Data source", customerId,
                $"{Models(source.Models)}{who} {(source.Models == 1 ? "reads" : "read")} from a data source that is not among the connections on its gateway. It may have been deleted.");
        }
        // Before customers are confirmed nothing can be matched, and saying so a thousand times helps no one.
        if (facts.Customers.Count > 0)
        {
            foreach (var connection in facts.Connections.Where(x => x.CustomerIds.Count == 0))
            {
                Add(ConnectionWithoutCustomer, "connection", connection.Id.ToString(), connection.Name, null,
                    "No semantic model uses it and its name points at no customer.");
            }

            foreach (var workspace in facts.Workspaces.Where(x => x.CustomerId is null))
            {
                Add(WorkspaceUnmatched, "workspace", workspace.Id.ToString(), workspace.Name, null,
                    "Its name does not follow the naming rule, so it belongs to no customer.");
            }
        }

        // Only when the host product has said who should exist is there anything to compare with.
        if (facts.Expected.Count > 0)
        {
            var found = facts.Customers.Values.Select(x => x.ToLowerInvariant()).ToHashSet();
            foreach (var expected in facts.Expected.Where(x => !found.Contains(x.Key)))
            {
                Add(ExpectedMissing, "expected-customer", expected.Key, expected.Name, null,
                    "It is on the list of expected customers, and no workspace was found for it. It may not have been onboarded yet.");
            }

            var wanted = facts.Expected.Select(x => x.Key).ToHashSet();
            foreach (var (customerId, name) in facts.Customers.Where(x => !wanted.Contains(x.Value.ToLowerInvariant())))
            {
                Add(NotExpected, "customer", customerId.ToString(), name, customerId,
                    "It has workspaces, and is not on the list of expected customers. It may have left and not been offboarded.");
            }
        }

        foreach (var stale in facts.Stale.Where(x => x.Status == Freshness.FreshnessStatus.Stale && facts.Customers.ContainsKey(x.CustomerId)))
        {
            Add(DataStale, "customer", stale.CustomerId.ToString(), Customer(stale.CustomerId), stale.CustomerId,
                stale.PromiseHours is { } own && own != facts.PromiseHours
                    ? $"{stale.Oldest} is {Freshness.FreshnessRules.Age(stale.AgeHours ?? 0)} old, older than the {Freshness.FreshnessRules.Age(own)} promised for it."
                    : $"Its data is {Freshness.FreshnessRules.Age(stale.AgeHours ?? 0)} old, older than the {Freshness.FreshnessRules.Age(facts.PromiseHours)} promised. Held back by {stale.Oldest}.");
        }

        // Usage is a business signal, not a fault: these are Info and never weigh on health.
        foreach (var customerId in facts.Inactive.Where(facts.Customers.ContainsKey))
        {
            Add(NothingOpened, "customer", customerId.ToString(), Customer(customerId), customerId,
                "None of its reports was opened in the last four weeks, in Power BI or through the host product. It may have stopped using them.");
        }

        foreach (var (key, customers) in facts.Unopened)
        {
            Add(NeverOpened, "catalog-item", $"{key.Kind}:{key.Name}", key.Name, null,
                $"No customer opened this {Kind(key.Kind)} in the last four weeks, though {(customers == 1 ? "1 customer has" : $"{customers} customers have")} it. "
                + "It may be one to retire rather than keep releasing.");
        }

        // Subscriptions are set up by people in Power BI; PBI-Ops reads them and can only say what it sees.
        foreach (var subscription in facts.Subscriptions)
        {
            var customerId = workspaces.GetValueOrDefault(subscription.WorkspaceId)?.CustomerId;
            var id = subscription.Id.ToString();
            var name = subscription.Title.Length > 0 ? subscription.Title : subscription.Report;
            var end = subscription.EndsAt?.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            switch (subscription.State)
            {
                case SubscriptionState.OwnerWithoutAccess:
                    Add(SubscriptionOwnerWithoutAccess, "subscription", id, name, customerId,
                        $"It sends {subscription.Report} and was set up by {subscription.Owner}, who is no longer listed with access to "
                        + $"{workspaces.GetValueOrDefault(subscription.WorkspaceId)?.Name ?? "its workspace"}. Power BI sends a subscription as the person who owns it, "
                        + "so it fails once they cannot open the report. If they have access through a group, dismiss this.");
                    break;
                case SubscriptionState.Ended:
                    Add(SubscriptionEnds, "subscription", id, name, customerId,
                        $"It sent {subscription.Report} until {end}, its end date in Power BI, and sends nothing now. Its owner, {subscription.Owner}, can give it a later end date.");
                    break;
                case SubscriptionState.Ending:
                    Add(SubscriptionEnds, "subscription", id, name, customerId,
                        $"It sends {subscription.Report} and stops on {end}, its end date in Power BI. Its owner, {subscription.Owner}, can give it a later one.");
                    break;
                case SubscriptionState.Off:
                    Add(SubscriptionOff, "subscription", id, name, customerId,
                        $"It is switched off in Power BI, so {subscription.Report} is not sent. {subscription.Owner} set it up. Dismiss this if it is off on purpose.");
                    break;
            }
        }

        foreach (var exception in facts.AccessExceptions)
        {
            if (workspaces.GetValueOrDefault(exception.WorkspaceId) is not { } workspace) continue;
            var parts = new List<string>();
            if (exception.Extra.Count > 0) parts.Add($"Has in addition: {string.Join(", ", exception.Extra)}.");
            if (exception.Missing.Count > 0) parts.Add($"Lacks: {string.Join(", ", exception.Missing)}.");
            Add(AccessDiffers, "workspace", workspace.Id.ToString(), workspace.Name, workspace.CustomerId, string.Join(" ", parts));
        }

        return findings;
    }
}
