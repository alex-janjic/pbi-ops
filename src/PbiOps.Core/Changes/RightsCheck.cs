using PbiOps.Core.Access;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;

namespace PbiOps.Core.Changes;

/// <summary>Whether the identity PBI-Ops signs in as may do something. Ordered from best to worst.</summary>
public enum RightStatus
{
    /// <summary>It may, as far as can be read.</summary>
    Ok,

    /// <summary>It cannot be told from outside. Never a polite word for "missing".</summary>
    Unknown,

    /// <summary>It may not. The step would fail.</summary>
    Missing,
}

/// <summary>One thing a plan needs the identity to be allowed to do, and whether it is.</summary>
/// <param name="Subject">What the right is on: a capacity, a workspace or several, a gateway, the tenant.</param>
/// <param name="What">What the plan does there, in a few words.</param>
/// <param name="Detail">Why the answer is what it is, in sentences an operator can act on.</param>
public sealed record RightCheck(string Subject, string What, RightStatus Status, string Detail);

/// <summary>What a live question about a right came back with.</summary>
/// <param name="Reason">What the source said, when it said no or did not answer.</param>
public sealed record RightAnswer(RightStatus Status, string? Reason = null);

/// <summary>
/// Asks Power BI the one question about rights that only the changing side can ask: whether the
/// identity administers a gateway. It reads; it changes nothing.
/// </summary>
public interface IRightsProbe
{
    /// <summary>Ok when Power BI hands the gateway over, which it does only to an admin of it. Never throws for a refusal.</summary>
    Task<RightAnswer> GatewayAdminAsync(Guid gatewayId, CancellationToken cancellationToken);
}

/// <summary>Who PBI-Ops signs in as, as far as it can tell. Nothing is trusted on the strength of these values; they are compared with what was imported.</summary>
/// <param name="Account">The account of a person's sign-in.</param>
/// <param name="ObjectId">The identity's object ID in Microsoft Entra, from the token it was issued.</param>
/// <param name="ClientId">The application (client) ID of a service principal or a user-assigned identity.</param>
public sealed record RightsIdentity(ConnectionKind Kind, string? Account, string? ObjectId, string? ClientId)
{
    /// <summary>False for an application, also for one that is signed in through the Azure CLI: that one is named by an ID, not an address.</summary>
    public bool IsPerson => Kind == ConnectionKind.AzureCli && Account?.Contains('@') != false;

    /// <summary>False when nothing is known that a grant could be compared with.</summary>
    public bool Known => !string.IsNullOrEmpty(Account) || !string.IsNullOrEmpty(ObjectId) || !string.IsNullOrEmpty(ClientId);

    /// <summary>
    /// True when the grant names this identity itself. Power BI lists a person by the address they sign in with and
    /// an application by an ID; which ID is not documented, so either of the two is taken.
    /// </summary>
    public bool Is(Grant grant) => grant.Kind != PrincipalKind.Group && new[] { Account, ObjectId, ClientId }
        .Any(x => !string.IsNullOrEmpty(x) && string.Equals(x, grant.PrincipalId.Trim(), StringComparison.OrdinalIgnoreCase));

    public string Say() => Kind switch
    {
        ConnectionKind.ServicePrincipal => $"the service principal {ClientId ?? ObjectId ?? ""}".TrimEnd(),
        ConnectionKind.ManagedIdentity => "the server's managed identity",
        ConnectionKind.Simulator => "the demo fleet",
        _ => Account ?? "the Azure CLI sign-in",
    };
}

/// <summary>What was read in order to answer. Everything here is a fact from the last import or from a read made just now.</summary>
/// <param name="Capacities">The right on each capacity the identity can see. Null when the capacities could not be read.</param>
/// <param name="Access">Who is on each workspace, as of the last import.</param>
/// <param name="Gateways">What Power BI answered when asked for each gateway.</param>
/// <param name="GatewayNames">What each gateway is called, as of the last import.</param>
/// <param name="Demo">True for the demo fleet, where there is nothing to lack.</param>
public sealed record RightsFacts(
    RightsIdentity Identity,
    IReadOnlyDictionary<Guid, CapacityRight?>? Capacities,
    IReadOnlyDictionary<Guid, IReadOnlyList<Grant>> Access,
    IReadOnlyDictionary<Guid, RightAnswer> Gateways,
    IReadOnlyDictionary<Guid, string> GatewayNames,
    bool Demo = false);

/// <summary>
/// Works out, before a plan is applied, which rights its steps need and whether the identity has them.
///
/// It says "missing" only where that was read, and "unknown" wherever it cannot be told from outside:
/// a tenant setting, or a role held through a group. It never guesses towards "ok".
/// </summary>
public static class RightsChecker
{
    /// <summary>How many workspace names a grouped check spells out.</summary>
    public const int NamesShown = 3;

    public const string DemoDetail = "The demo fleet lives on this machine, so there is nothing to lack.";

    /// <summary>What a step asks of the role on a workspace that exists already. Ordered from least to most.</summary>
    private enum Need
    {
        Content,
        TakeOver,
        Access,
        Delete,
    }

    /// <summary>The capacities whose rights the plan depends on.</summary>
    public static IReadOnlyList<Guid> CapacitiesOf(IReadOnlyList<FleetOperation> operations) =>
        [.. operations.OfType<CreateWorkspace>().Select(x => x.CapacityId).Distinct()];

    /// <summary>The gateways the plan creates, deletes or uses connections on.</summary>
    public static IReadOnlyList<Guid> GatewaysOf(IReadOnlyList<FleetOperation> operations) =>
        [.. operations.Select(GatewayOf).Where(x => x.Uses && x.Id is not null).Select(x => x.Id!.Value).Distinct()];

    /// <summary>The workspaces the plan works in that exist already.</summary>
    public static IReadOnlyList<Guid> WorkspacesOf(IReadOnlyList<FleetOperation> operations) =>
        [.. operations.SelectMany(x => x.ExistingWorkspaces).Distinct()];

    public static IReadOnlyList<RightCheck> Check(IReadOnlyList<FleetOperation> operations, RightsFacts facts)
    {
        var checks = new List<RightCheck>();
        checks.AddRange(Capacities(operations, facts));
        checks.AddRange(Workspaces(operations, facts));
        checks.AddRange(Gateways(operations, facts));

        if (facts.Demo) checks = [.. checks.Select(x => x with { Status = RightStatus.Ok, Detail = DemoDetail })];

        // Worst first; within one answer, in the order the plan needs them.
        return [.. checks.OrderByDescending(x => x.Status)];
    }

    /* ------------------------------ Capacities ------------------------------ */

    private static IEnumerable<RightCheck> Capacities(IReadOnlyList<FleetOperation> operations, RightsFacts facts)
    {
        var creates = operations.OfType<CreateWorkspace>().ToList();
        if (creates.Count == 0) yield break;

        // Whether the identity may create a workspace at all is a tenant setting, which nothing outside the admin portal can read.
        yield return new RightCheck(
            "The tenant", $"Create {Count(creates.Count, "workspace", "workspaces")}", RightStatus.Unknown,
            facts.Identity.IsPerson
                ? "Whether this account may create workspaces is a tenant setting, which cannot be read from outside. "
                    + "In the Fabric admin portal it is the workspace setting that says who can create workspaces."
                : "Whether a service principal may create workspaces is a tenant setting, which cannot be read from outside. "
                    + "In the Fabric admin portal, \"Service principals can create workspaces, connections, and deployment pipelines\" must be on for it.");

        foreach (var capacity in creates.GroupBy(x => x.CapacityId))
        {
            var what = $"Put {Count(capacity.Count(), "workspace", "workspaces")} on it";
            var subject = $"Capacity {capacity.First().CapacityName}";
            const string Needs = "Putting a workspace on a capacity needs admin rights or assign permissions on it.";

            if (facts.Capacities is null)
            {
                yield return new RightCheck(subject, what, RightStatus.Unknown, "The capacities could not be read just now, so this could not be checked.");
            }
            else if (!facts.Capacities.TryGetValue(capacity.Key, out var right))
            {
                yield return new RightCheck(subject, what, RightStatus.Missing, $"Power BI does not list this capacity for {facts.Identity.Say()}. {Needs}");
            }
            else
            {
                yield return right switch
                {
                    CapacityRight.Admin => new RightCheck(subject, what, RightStatus.Ok, "It has admin rights on this capacity."),
                    CapacityRight.Assign => new RightCheck(subject, what, RightStatus.Ok, "It has assign permissions on this capacity."),
                    CapacityRight.None => new RightCheck(subject, what, RightStatus.Missing, $"It can see this capacity and has no rights on it. {Needs}"),
                    _ => new RightCheck(subject, what, RightStatus.Unknown, $"Power BI did not say which rights it has on this capacity. {Needs}"),
                };
            }
        }
    }

    /* ------------------------------ Workspaces ------------------------------ */

    private static IEnumerable<RightCheck> Workspaces(IReadOnlyList<FleetOperation> operations, RightsFacts facts)
    {
        var needs = new Dictionary<Guid, (string Name, SortedSet<Need> Needs)>();
        foreach (var operation in operations)
        {
            foreach (var id in operation.ExistingWorkspaces)
            {
                if (!needs.TryGetValue(id, out var entry)) needs[id] = entry = (operation.InWorkspace ?? "a workspace", []);
                entry.Needs.Add(NeedOf(operation));
            }
        }

        var answers = needs.Select(x =>
        {
            var what = string.Join(", ", x.Value.Needs.Select(Say));
            what = char.ToUpperInvariant(what[0]) + what[1..];
            var (status, detail) = Judge(x.Value.Needs, facts, x.Key);
            return (x.Value.Name, What: what, Status: status, Detail: detail);
        });

        // A rollout to every customer asks the same of every workspace. One line says it for all of them.
        foreach (var group in answers.GroupBy(x => (x.What, x.Status, x.Detail)))
        {
            var names = group.Select(x => x.Name).ToList();
            yield return names.Count == 1
                ? new RightCheck($"Workspace {names[0]}", group.Key.What, group.Key.Status, group.Key.Detail)
                : new RightCheck(
                    $"{names.Count:N0} workspaces", group.Key.What, group.Key.Status,
                    $"{group.Key.Detail} They are {string.Join(", ", names.Take(NamesShown))}{(names.Count > NamesShown ? $" and {names.Count - NamesShown:N0} more" : "")}.");
        }
    }

    private static (RightStatus Status, string Detail) Judge(IReadOnlyCollection<Need> needs, RightsFacts facts, Guid workspaceId)
    {
        if (!facts.Identity.Known)
        {
            return (RightStatus.Unknown, "PBI-Ops could not tell who it signs in as, so it could not look for it among those who have access.");
        }

        var own = facts.Access.GetValueOrDefault(workspaceId)?.Where(facts.Identity.Is).ToList() ?? [];
        if (own.Count == 0)
        {
            return (RightStatus.Unknown,
                "As of the last import it is not listed on the workspace itself. It may still have a role through a group, which PBI-Ops cannot see.");
        }

        // Listed more than once, the highest role counts.
        var role = new[] { "Admin", "Member", "Contributor", "Viewer" }
            .FirstOrDefault(x => own.Any(g => string.Equals(g.Role, x, StringComparison.OrdinalIgnoreCase))) ?? own[0].Role;

        // The worst answer decides; where two steps are judged alike, the more demanding one is the one named.
        return needs.OrderByDescending(x => x).Select(need => Judge(need, role)).OrderByDescending(x => x.Status).First();
    }

    private static (RightStatus Status, string Detail) Judge(Need need, string role)
    {
        var listed = $"As of the last import it is listed as {role}.";
        bool Is(params string[] roles) => roles.Contains(role, StringComparer.OrdinalIgnoreCase);

        return need switch
        {
            _ when Is("Admin") => (RightStatus.Ok, listed),

            Need.Delete => (RightStatus.Missing, $"{listed} Only an Admin can delete a workspace."),

            Need.Access when Is("Member") => (RightStatus.Unknown,
                $"{listed} A Member can give access up to its own role and cannot change an Admin, so whether this works depends on who the step names."),
            Need.Access => (RightStatus.Missing, $"{listed} Changing who has access needs Admin, or Member for roles up to Member."),

            Need.TakeOver when Is("Member", "Contributor") => (RightStatus.Unknown,
                $"{listed} Pointing an item at a connection or switching its refresh schedule on first takes the item over. "
                + "PBI-Ops is sure that works for an Admin and is not sure it does for this role."),
            Need.TakeOver => (RightStatus.Missing, $"{listed} That role can read and cannot change anything in the workspace."),

            _ when Is("Member", "Contributor") => (RightStatus.Ok, listed),
            _ => (RightStatus.Missing, $"{listed} Publishing, replacing, deleting and refreshing content needs Contributor or more."),
        };
    }

    private static Need NeedOf(FleetOperation operation) => operation switch
    {
        DeleteWorkspace => Need.Delete,
        GrantAccess or RevokeAccess => Need.Access,
        BindToConnection or EnableRefreshSchedule => Need.TakeOver,
        PublishItem or DeleteItem or RefreshModel => Need.Content,
        // A kind of step this check was never taught: ask for the most, so it cannot be waved through.
        _ => Need.Delete,
    };

    private static string Say(Need need) => need switch
    {
        Need.Delete => "delete the workspace",
        Need.Access => "change who has access",
        Need.TakeOver => "point items at a connection or switch refresh schedules on",
        _ => "publish, delete or refresh content",
    };

    /* ------------------------------- Gateways ------------------------------- */

    private static (bool Uses, Guid? Id) GatewayOf(FleetOperation operation) => operation switch
    {
        CreateConnection create => (true, create.GatewayId),
        DeleteConnection delete => (true, delete.GatewayId),
        BindToConnection bind => (true, bind.GatewayId),
        _ => (false, null),
    };

    private static IEnumerable<RightCheck> Gateways(IReadOnlyList<FleetOperation> operations, RightsFacts facts)
    {
        const string Needs = "Creating, deleting and using connections on a gateway needs admin permissions on that gateway.";

        foreach (var gateway in operations.Select(x => (Operation: x, Gateway: GatewayOf(x))).Where(x => x.Gateway.Uses).GroupBy(x => x.Gateway.Id))
        {
            var steps = gateway.Select(x => x.Operation).ToList();
            var parts = new[]
            {
                steps.OfType<CreateConnection>().Count() is > 0 and var creates ? $"create {Count(creates, "connection", "connections")}" : null,
                steps.OfType<DeleteConnection>().Count() is > 0 and var deletes ? $"delete {Count(deletes, "connection", "connections")}" : null,
                steps.OfType<BindToConnection>().Count() is > 0 and var binds ? $"point {Count(binds, "item", "items")} at a connection" : null,
            }.Where(x => x is not null).ToList();
            var what = string.Join(", ", parts);
            what = char.ToUpperInvariant(what[0]) + what[1..];

            if (gateway.Key is not { } id)
            {
                yield return new RightCheck(
                    "No gateway", what, RightStatus.Missing,
                    $"It is not known which gateway {(steps.Count == 1 ? "this step works" : "these steps work")} on, so {(steps.Count == 1 ? "it" : "they")} cannot be carried out.");
                continue;
            }

            // The name as of the last import, or the one the plan itself was written with.
            var name = facts.GatewayNames.GetValueOrDefault(id) ?? steps.OfType<CreateConnection>().Select(x => x.GatewayName).FirstOrDefault(x => !string.IsNullOrEmpty(x));
            var subject = $"Gateway {name ?? id.ToString()}";
            yield return facts.Gateways.GetValueOrDefault(id) switch
            {
                { Status: RightStatus.Ok } => new RightCheck(subject, what, RightStatus.Ok, "Power BI hands this gateway over to it, which it does only for an admin of the gateway."),
                { Status: RightStatus.Missing } missing => new RightCheck(subject, what, RightStatus.Missing, $"{missing.Reason ?? "Power BI does not hand this gateway over to it."} {Needs}"),
                { } unknown => new RightCheck(subject, what, RightStatus.Unknown, $"{unknown.Reason ?? "Power BI did not answer."} {Needs}"),
                null => new RightCheck(subject, what, RightStatus.Unknown, $"Power BI was not asked about this gateway. {Needs}"),
            };
        }
    }

    private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";
}
