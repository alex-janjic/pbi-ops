using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;

namespace PbiOps.Core.Changes;

/// <summary>Someone the operator names to be given access to a new customer's workspaces.</summary>
/// <param name="Principal">A user's email address, or the object ID of a user, a group or an application.</param>
/// <param name="Kind">Defaults to a user.</param>
/// <param name="Role">Admin, Member, Contributor or Viewer. Defaults to Admin.</param>
public sealed record NewGrant(string? Principal, PrincipalKind? Kind = null, string? Role = null);

/// <param name="Name">The customer's name, as it appears in workspace names.</param>
/// <param name="CapacityId">The capacity the workspaces go on. May be left out when exactly one is in scope.</param>
/// <param name="Prefix">The start of the workspace name, one of the naming rule's. May be left out when the rule has exactly one.</param>
/// <param name="ConnectionPaths">Where each connection points, by the ending of its name, for those the operator set by hand.</param>
/// <param name="WithConnections">False to create no connections. Reports are then published without being pointed at one.</param>
/// <param name="Access">Which of the usual grants the new workspaces get, by principal. Null for all of them; empty for none.</param>
/// <param name="AddAccess">Who else is given access, named by the operator. This is how access is stated while there is no fleet to learn it from.</param>
/// <param name="Packs">The packs the customer is given, by ID. Their reports are published with the standard ones. Packs the customer was given ahead of time, by its name, are part of the plan without being asked for.</param>
public sealed record OnboardRequest(
    string? Name, Guid? CapacityId, string? Prefix, IReadOnlyDictionary<string, string>? ConnectionPaths,
    bool WithConnections = true, IReadOnlyList<string>? Access = null, IReadOnlyList<NewGrant>? AddAccess = null, IReadOnlyList<Guid>? Packs = null);

/// <summary>
/// Writes the plan that sets a new customer up the way the rest of the fleet
/// is set up. Nothing is declared in advance: the workspace names follow the
/// confirmed naming rule, access follows what most workspaces have, connections
/// follow how most customers' connections are made, and the reports are the
/// standard ones.
///
/// The first customer of a fleet has nobody to follow. Its workspaces are named
/// by the rule the operator wrote, it is given the reports ruled standard that
/// have a release, and access is whoever the operator names. Its connections
/// are made the way the operator wrote down, where they did.
/// </summary>
public static class OnboardingPlanner
{
    public const int MaximumNameLength = 100;
    public const int MaximumNamedGrants = 20;

    private static readonly string[] Roles = ["Admin", "Member", "Contributor", "Viewer"];

    public static PlanningResult Plan(PlanningFacts facts, OnboardRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var rule = facts.NamingRule;
        if (rule is null)
        {
            return PlanningResult.Invalid("name", "Confirm how workspace names map to customers first. A new customer's workspaces are named by that rule.");
        }

        var name = (request.Name ?? "").Trim();
        if (name.Length == 0) errors["name"] = ["Give the customer a name."];
        else if (name.Length > MaximumNameLength) errors["name"] = [$"Use at most {MaximumNameLength} characters."];

        string? prefix = null;
        if (rule.Prefixes.Count == 0) prefix = "";
        else if (request.Prefix is null && rule.Prefixes.Count == 1) prefix = rule.Prefixes[0].Text;
        else if (rule.Prefixes.FirstOrDefault(x => string.Equals(x.Text, request.Prefix, StringComparison.OrdinalIgnoreCase)) is { } known) prefix = known.Text;
        else errors["prefix"] = ["Choose one of the starts in the naming rule."];

        PlanCapacity? capacity = null;
        if (request.CapacityId is null && facts.Capacities.Count == 1) capacity = facts.Capacities[0];
        else if (facts.Capacities.FirstOrDefault(x => x.Id == request.CapacityId) is { } chosen) capacity = chosen;
        else errors["capacityId"] = ["Choose one of the capacities in scope."];

        var grants = facts.UsualAccess;
        if (request.Access is { } asked)
        {
            grants = [.. facts.UsualAccess.Where(x => asked.Contains(x.PrincipalId, StringComparer.OrdinalIgnoreCase))];
            if (asked.Any(x => !facts.UsualAccess.Any(g => string.Equals(g.PrincipalId, x, StringComparison.OrdinalIgnoreCase))))
            {
                errors["access"] = ["Choose only from the grants most workspaces share."];
            }
        }

        var packs = (request.Packs ?? []).Distinct().Select(id => facts.Expected.Packs.FirstOrDefault(x => x.Id == id)).ToList();
        if (packs.Any(x => x is null)) errors["packs"] = ["Choose only from the packs that exist."];

        var named = NamedGrants(request.AddAccess, errors);
        // Someone named by hand is given exactly the role asked for, also when most workspaces give them another.
        var usual = grants.Where(x => !named.Any(n => string.Equals(n.PrincipalId, x.PrincipalId, StringComparison.OrdinalIgnoreCase))).ToList();
        grants = [.. usual, .. named];

        if (errors.Count == 0)
        {
            // The name must read back as this customer under the rule, or the next import files it somewhere else.
            var main = prefix + name;
            var read = rule.Match(main);
            if (read is null || !string.Equals(read.DisplayName, name, StringComparison.Ordinal))
            {
                errors["name"] = ["Under the naming rule that name would not read back as this customer."];
            }
            else if (facts.Customers.FirstOrDefault(x => x.Key == read.Key) is { } known_
                && (read.Environment is null || facts.MainsOf(known_.Id).Any(x =>
                    x.Environment is null || string.Equals(x.Environment, read.Environment, StringComparison.OrdinalIgnoreCase))))
            {
                // A customer that exists can still be set up in an environment it is not in yet. Where it is not
                // known which environment its workspace is in, it is taken to be there already.
                errors["name"] = ["A customer of that name exists already."];
            }
            else if (facts.Workspaces.Any(x => string.Equals(x.Name, main, StringComparison.OrdinalIgnoreCase)))
            {
                errors["name"] = [$"A workspace called {main} exists already."];
            }
        }

        if (errors.Count > 0) return PlanningResult.Invalid(errors);

        var steps = new List<StepDraft>();
        var notes = new List<string>();
        int Add(FleetOperation operation)
        {
            steps.Add(new StepDraft(operation, CustomerName: name));
            return steps.Count;
        }

        var mainName = prefix + name;
        // A customer that is in another environment already is the same customer, set up once more.
        var into = rule.Match(mainName)!;
        var existing = facts.Customers.FirstOrDefault(x => x.Key == into.Key);
        if (existing is not null)
        {
            var where = facts.MainsOf(existing.Id).Select(x => x.Environment).Where(x => x is not null).Select(x => x!).ToList();
            notes.Add($"{existing.Name} is a customer already{(where.Count > 0 ? $", in {string.Join(" and ", where)}" : "")}. This sets it up in {into.Environment} as well.");
        }

        var mainStep = Add(new CreateWorkspace(mainName, capacity!.Id, capacity.Name));
        foreach (var grant in grants)
        {
            Add(new GrantAccess(ItemRef.CreatedBy(mainStep), mainName, grant.PrincipalId, grant.DisplayName, grant.Kind, grant.Role));
        }

        // Someone named by hand in place of a usual grant has not been left out.
        var leftOut = facts.UsualAccess.Count(x => !grants.Any(g => string.Equals(g.PrincipalId, x.PrincipalId, StringComparison.OrdinalIgnoreCase)));
        if (grants.Count == 0 && facts.Workspaces.Count == 0)
        {
            notes.Add("No access is added: there is no workspace yet to learn from who usually has access, and nobody was named. "
                + "Only the identity PBI-Ops connects with can open the new workspace.");
        }
        else if (facts.UsualAccess.Count == 0)
        {
            if (named.Count == 0) notes.Add("No access is added: the fleet has no set of grants that most workspaces share.");
        }
        else if (grants.Count == 0)
        {
            notes.Add("No access is added, as asked. Whoever applies the plan is the only one who can open the new workspace.");
        }
        else if (leftOut > 0)
        {
            notes.Add($"{Count(leftOut, "of the usual grants is", "of the usual grants are")} left out, as asked.");
        }

        var templates = request.WithConnections ? ConnectionTemplates.For(facts) : [];
        var connections = new List<(ConnectionTemplate Template, int Step, string Name)>();
        foreach (var template in templates)
        {
            var path = request.ConnectionPaths?.FirstOrDefault(x => string.Equals(x.Key, template.NamePattern, StringComparison.OrdinalIgnoreCase)).Value;
            path = string.IsNullOrWhiteSpace(path) ? template.PathFor(name) : path.Trim();
            var connection = mainName + template.NamePattern;
            connections.Add((template, Add(new CreateConnection(
                connection, template.Type, template.GatewayId, template.GatewayId is null ? null : facts.GatewayName(template.GatewayId), path, template.CredentialType,
                template.PrivacyLevel)), connection));
        }

        if (!request.WithConnections)
        {
            notes.Add("No connection is created, as asked. Reports are published without being pointed at one, so those that read a database show no data yet.");
        }
        else if (templates.Count == 0 && facts.Customers.Count == 0)
        {
            notes.Add("No connection is created: there is no customer yet to learn from how connections are made, and none was written down. "
                + "Reports are published without being pointed at one, so those that read a database show no data. "
                + "To have connections made with every customer, say how on the Connections screen and write this plan again.");
        }
        else if (templates.Count == 0)
        {
            notes.Add("No connection is created: too few customers have connections named after their workspace to learn how they are made, and none was written down. "
                + "Say how on the Connections screen to have them made.");
        }

        var blank = steps.Select(x => x.Operation).OfType<CreateConnection>()
            .Where(x => x.Path is null || ConnectionTemplates.Blanks(x.Path).Count > 0).Select(x => x.ConnectionName).ToList();
        if (blank.Count > 0)
        {
            notes.Add($"Where {Count(blank.Count, "connection points", "connections point")} is not complete, because part of it differs for every customer: "
                + $"{Listed(blank)}. Write the plan again with {(blank.Count == 1 ? "it" : "them")} filled in before applying.");
        }

        // Each kind of item reads through the kind of connection the fleet uses for it.
        var choice = BindingChoice.Resolve(templates, facts.Binding);
        var forModels = connections.Where(x => x.Template == choice.Models).Cast<(ConnectionTemplate, int Step, string Name)?>().FirstOrDefault();
        var forPaginated = connections.Where(x => x.Template == choice.Paginated).Cast<(ConnectionTemplate, int Step, string Name)?>().FirstOrDefault();

        // Another system may have said what this customer bought before it existed. The plan follows that without being asked.
        var customerKey = rule.Match(mainName)!.Key;
        var askedFor = packs.Select(x => x!).ToList();
        var already = facts.Expected.Packs.Where(x => x.CustomerKeys?.Contains(customerKey) == true).ToList();
        var given = already.Concat(askedFor.Where(x => already.All(a => a.Id != x.Id))).ToList();

        // The standard reports, and those of the packs this customer has or is given.
        var reports = facts.Standard.Concat(given.SelectMany(x => x.Items)).Distinct().Where(x => x.Kind != CatalogKind.SemanticModel)
            .OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var unreleased = new List<string>();
        var unbound = 0;

        foreach (var key in reports)
        {
            if (!facts.Releases.TryGetValue(key, out var release))
            {
                unreleased.Add(key.Name);
                continue;
            }

            Add(new PublishItem(ItemRef.CreatedBy(mainStep), mainName, key.Name, key.Kind, release.Id, release.Version, Replaces: false));

            var target = key.Kind == CatalogKind.PowerBiReport ? forModels : forPaginated;
            if (target is { } bound)
            {
                // An interactive report brings its semantic model, and it is the model that reads the data.
                var kind = key.Kind == CatalogKind.PowerBiReport ? CatalogKind.SemanticModel : CatalogKind.PaginatedReport;
                Add(new BindToConnection(ItemRef.CreatedBy(mainStep), mainName, null, key.Name, kind, ItemRef.CreatedBy(bound.Step), bound.Name, bound.Item1.GatewayId));
            }
            else
            {
                unbound++;
            }
        }

        if (unreleased.Count > 0)
        {
            notes.Add($"{(given.Count == 0 ? Count(unreleased.Count, "standard report has", "standard reports have") : Count(unreleased.Count, "report has", "reports have"))} no release uploaded and "
                + $"{(unreleased.Count == 1 ? "is" : "are")} not part of this plan: {Listed(unreleased)}. Upload a release in the catalog to include {(unreleased.Count == 1 ? "it" : "them")}.");
        }

        // Where no connection is made at all, the note about connections has said it already.
        if (unbound > 0 && request.WithConnections && (templates.Count > 0 || facts.Customers.Count > 0))
        {
            notes.Add($"{Count(unbound, "report is", "reports are")} published without being pointed at a connection, because it could not be told which connection they use.");
        }

        var orphans = facts.Standard.Count(x => x.Kind == CatalogKind.SemanticModel && !reports.Any(r => r.Kind == CatalogKind.PowerBiReport && r.Name == x.Name));
        if (orphans > 0)
        {
            notes.Add($"{Count(orphans, "standard semantic model has", "standard semantic models have")} no report of the same name and cannot be published on {(orphans == 1 ? "its" : "their")} own.");
        }

        if (already.Count > 0)
        {
            notes.Add($"{name} was already given the {(already.Count == 1 ? "pack" : "packs")} {Listed([.. already.Select(x => x.Name)])}, "
                + $"so {(already.Count == 1 ? "its" : "their")} reports are part of this plan.");
        }

        // What was given ahead of time is on record already. Only what is asked for here is recorded when the plan is applied.
        var fresh = askedFor.Where(x => already.All(a => a.Id != x.Id)).ToList();
        if (fresh.Count > 0)
        {
            notes.Add($"When this plan is applied, {name} is recorded as having the {(fresh.Count == 1 ? "pack" : "packs")} {Listed([.. fresh.Select(x => x.Name)])}.");
        }

        return PlanningResult.Of(new PlanDraft(
            existing is null ? $"Onboard {name}" : $"Onboard {name} in {into.Environment}", steps, notes,
            fresh.Count == 0 ? null : new PackGift(customerKey, [.. fresh.Select(x => x.Id)])));
    }

    /// <summary>Reads who the operator named. An entry that cannot be used is said to be wrong, never guessed at.</summary>
    private static List<Grant> NamedGrants(IReadOnlyList<NewGrant>? asked, Dictionary<string, string[]> errors)
    {
        var named = new List<Grant>();
        if (asked is null || asked.Count == 0) return named;

        string? problem = asked.Count > MaximumNamedGrants ? $"Name at most {MaximumNamedGrants} people or groups." : null;
        foreach (var entry in problem is null ? asked : [])
        {
            var principal = (entry.Principal ?? "").Trim();
            var kind = entry.Kind ?? PrincipalKind.User;
            var role = Roles.FirstOrDefault(x => string.Equals(x, (entry.Role ?? "Admin").Trim(), StringComparison.OrdinalIgnoreCase));
            var isId = Guid.TryParse(principal, out _);

            if (principal.Length == 0) problem = "Say who is given access, or remove the empty row.";
            else if (principal.Length > 200) problem = "Use at most 200 characters for each one.";
            else if (role is null) problem = "Choose Admin, Member, Contributor or Viewer.";
            else if (kind != PrincipalKind.User && !isId)
            {
                problem = $"Give the object ID of the {(kind == PrincipalKind.Group ? "group" : "application")} \"{principal}\", "
                    + "a value like 11111111-2222-3333-4444-555555555555. Power BI does not take its name.";
            }
            else if (kind == PrincipalKind.User && !isId && (principal.IndexOf('@') <= 0 || principal.EndsWith('@') || principal.Any(char.IsWhiteSpace)))
            {
                problem = $"\"{principal}\" is not an email address. Give the address the user signs in with.";
            }
            else if (named.Any(x => string.Equals(x.PrincipalId, principal, StringComparison.OrdinalIgnoreCase)))
            {
                problem = $"\"{principal}\" is named twice.";
            }
            else
            {
                named.Add(new Grant(principal, principal, kind, role));
            }

            if (problem is not null) break;
        }

        if (problem is null) return named;
        errors["addAccess"] = [problem];
        return [];
    }

    internal static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";

    internal static string Listed(IReadOnlyList<string> names, int show = 3) =>
        string.Join(", ", names.Take(show)) + (names.Count > show ? $" and {names.Count - show:N0} more" : "");
}

/// <summary>
/// Writes the plan that removes a customer: its workspaces, with everything
/// in them, and the connections that only it uses.
/// </summary>
public static class OffboardingPlanner
{
    public static PlanningResult Plan(PlanningFacts facts, Guid? customerId)
    {
        if (facts.Customers.FirstOrDefault(x => x.Id == customerId) is not { } customer)
        {
            return PlanningResult.Invalid("customerId", "No such customer.");
        }

        var steps = new List<StepDraft>();
        var notes = new List<string>();
        void Add(FleetOperation operation) => steps.Add(new StepDraft(operation, customer.Id, customer.Name));

        var items = facts.Items.ToLookup(x => x.WorkspaceId);

        foreach (var workspace in facts.Workspaces.Where(x => x.CustomerId == customer.Id).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            Add(new DeleteWorkspace(
                ItemRef.Existing(workspace.Id), workspace.Name,
                items[workspace.Id].Count(x => x.Kind != CatalogKind.SemanticModel),
                items[workspace.Id].Count(x => x.Kind == CatalogKind.SemanticModel)));
        }

        var theirs = facts.Connections.Where(x => x.CustomerIds.Contains(customer.Id)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var connection in theirs.Where(x => x.CustomerIds.Count == 1))
        {
            Add(new DeleteConnection(connection.Id, connection.GatewayId, connection.Name));
        }

        var shared = theirs.Where(x => x.CustomerIds.Count > 1).Select(x => x.Name).ToList();
        if (shared.Count > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(shared.Count, "connection is", "connections are")} shared with other customers and left alone: {OnboardingPlanner.Listed(shared)}.");
        }

        if (steps.Count == 0)
        {
            return PlanningResult.Invalid("customerId", "Nothing imported belongs to this customer, so there is nothing to remove.");
        }

        notes.Add("Deleting a workspace cannot be undone from here. Power BI keeps a deleted workspace for a while, and an administrator can restore it there.");
        return PlanningResult.Of(new PlanDraft($"Offboard {customer.Name}", steps, notes));
    }
}
