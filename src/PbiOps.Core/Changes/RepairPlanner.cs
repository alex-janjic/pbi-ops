using PbiOps.Core.Catalog;
using PbiOps.Core.Findings;

namespace PbiOps.Core.Changes;

/// <param name="CustomerId">One customer, or null for the whole fleet.</param>
/// <param name="IncludePaginated">True to point every paginated report at its connection too. They cannot be traced, so this is never done unasked.</param>
public sealed record RebindRequest(Guid? CustomerId, bool? IncludePaginated);

/// <summary>
/// Writes the plan that points semantic models at their own customer's
/// connection: every model that reads from a data source which is not one of
/// its customer's connections, whether that source has gone or is someone else's.
/// </summary>
public static class RebindPlanner
{
    public static PlanningResult Plan(PlanningFacts facts, RebindRequest request)
    {
        if (request.CustomerId is { } only && facts.Customers.All(x => x.Id != only))
        {
            return PlanningResult.Invalid("customerId", "No such customer.");
        }

        var chooser = new ConnectionChooser(facts);
        var owners = facts.Connections.ToDictionary(x => x.Id, x => x.CustomerIds);
        var sources = facts.ModelSources.ToLookup(x => x.ModelId, x => x.DatasourceId);
        var itemsByWorkspace = facts.Items.ToLookup(x => x.WorkspaceId);
        var steps = new List<StepDraft>();
        var notes = new List<string>();
        var right = 0;
        var noConnection = new List<string>();
        var index = 0;

        foreach (var customer in facts.Customers.Where(x => request.CustomerId is null || x.Id == request.CustomerId)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mine = new List<FleetOperation>();
            var lacksConnection = false;

            foreach (var workspace in facts.Workspaces.Where(x => x.CustomerId == customer.Id).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                // Each environment reads through its own connections.
                var models = chooser.For(customer.Id, CatalogKind.SemanticModel, workspace);
                var paginated = chooser.For(customer.Id, CatalogKind.PaginatedReport, workspace);

                foreach (var item in itemsByWorkspace[workspace.Id].OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (item.Kind == CatalogKind.SemanticModel)
                    {
                        // A model with no data source on record reads nothing through a gateway; there is nothing to point.
                        var reads = sources[item.Id].ToList();
                        if (reads.Count == 0) continue;
                        if (reads.All(x => owners.TryGetValue(x, out var customers) && customers.Contains(customer.Id)))
                        {
                            right++;
                            continue;
                        }

                        if (models is null) lacksConnection = true;
                        else mine.Add(new BindToConnection(ItemRef.Existing(workspace.Id), workspace.Name, item.Id, item.Name, item.Kind, ItemRef.Existing(models.Id), models.Name, models.GatewayId));
                    }
                    else if (item.Kind == CatalogKind.PaginatedReport && request.IncludePaginated == true)
                    {
                        if (paginated is null) lacksConnection = true;
                        else mine.Add(new BindToConnection(ItemRef.Existing(workspace.Id), workspace.Name, item.Id, item.Name, item.Kind, ItemRef.Existing(paginated.Id), paginated.Name, paginated.GatewayId));
                    }
                }
            }

            if (lacksConnection) noConnection.Add(customer.Name);
            if (mine.Count == 0) continue;

            var wave = Waves.Of(index++);
            steps.AddRange(mine.Select(x => new StepDraft(x, customer.Id, customer.Name, wave)));
        }

        if (steps.Count == 0)
        {
            return PlanningResult.Invalid("customerId", noConnection.Count > 0
                ? $"Nothing can be pointed anywhere: no connection was found for {OnboardingPlanner.Listed(noConnection)}."
                : request.IncludePaginated == true
                    ? "There is nothing to point at a connection."
                    : "Every semantic model already reads from one of its own customer's connections.");
        }

        if (right > 0)
        {
            notes.Add(right == 1
                ? "1 semantic model already reads from a connection of its own customer and is left alone."
                : $"{right:N0} semantic models already read from a connection of their own customer and are left alone.");
        }

        if (noConnection.Count > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(noConnection.Count, "customer has", "customers have")} items with no connection to point them at, and those are left out: {OnboardingPlanner.Listed(noConnection)}.");
        }

        if (request.IncludePaginated == true)
        {
            notes.Add("Paginated reports are all pointed at their customer's connection, because Power BI does not say which one a paginated report uses now.");
        }

        var who = request.CustomerId is null ? "the fleet" : facts.Customers.First(x => x.Id == request.CustomerId).Name;
        return PlanningResult.Of(new PlanDraft($"Point {OnboardingPlanner.Count(steps.Count, "item", "items")} of {who} at the right connection", steps, notes));
    }
}

/// <summary>How customers are spread over waves when a plan covers many: one goes first, the rest follow in groups.</summary>
public static class Waves
{
    public static int Of(int customerIndex, int first = RolloutPlanner.DefaultFirstWave, int size = RolloutPlanner.DefaultWaveSize) =>
        customerIndex < first ? 1 : 2 + (customerIndex - first) / size;
}

/// <param name="Rules">Which kinds of finding to act on, by rule code. Null or empty for every kind that can be repaired.</param>
/// <param name="CustomerId">One customer, or null for the whole fleet.</param>
public sealed record RepairRequest(IReadOnlyList<string>? Rules, Guid? CustomerId);

/// <summary>
/// Writes the plan that acts on open findings. A finding is repaired by the
/// one obvious change that would make it go away: a failed refresh is started
/// again, a schedule is switched back on, a missing report is published, a
/// missing grant is given, a missing connection is created, a model reading
/// from a source that has gone is pointed at its customer's connection.
/// Nothing is ever removed by a repair.
/// </summary>
public static class RepairPlanner
{
    /// <summary>The kinds of finding a repair can act on.</summary>
    public static readonly IReadOnlyList<string> Repairable =
    [
        FindingRules.RefreshFailed, FindingRules.ScheduleOff, FindingRules.MissingStandard,
        FindingRules.AccessDiffers, FindingRules.NoConnection, FindingRules.UnseenDataSource,
    ];

    public static PlanningResult Plan(PlanningFacts facts, RepairRequest request)
    {
        var rules = (request.Rules is { Count: > 0 } asked ? asked : Repairable).Distinct().ToList();
        if (rules.FirstOrDefault(x => !Repairable.Contains(x)) is { } unknown)
        {
            return PlanningResult.Invalid("rules", FindingRules.Titles.TryGetValue(unknown, out var ruleTitle)
                ? $"\"{ruleTitle}\" cannot be repaired by a plan. It needs a person."
                : "That is not a kind of finding.");
        }

        if (request.CustomerId is { } only && facts.Customers.All(x => x.Id != only))
        {
            return PlanningResult.Invalid("customerId", "No such customer.");
        }

        var customers = facts.Customers.ToDictionary(x => x.Id);
        var workspaces = facts.Workspaces.ToDictionary(x => x.Id);
        var items = facts.Items.ToDictionary(x => x.Id);
        var mains = facts.Mains();
        var itemsByWorkspace = facts.Items.ToLookup(x => x.WorkspaceId);
        var chooser = new ConnectionChooser(facts);
        var templates = ConnectionTemplates.For(facts);

        var steps = new List<StepDraft>();
        var notes = new List<string>();
        var unreleased = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var extras = 0;
        var blanks = new List<string>();
        var unpointable = 0;

        void Add(FleetOperation operation, Guid? customerId) => steps.Add(new StepDraft(
            operation, customerId, customerId is { } id && customers.TryGetValue(id, out var customer) ? customer.Name : null));

        var findings = facts.OpenFindings
            .Where(x => rules.Contains(x.Rule) && (request.CustomerId is null || x.CustomerId == request.CustomerId))
            .OrderBy(x => x.CustomerId is { } id && customers.TryGetValue(id, out var c) ? c.Name : "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => rules.IndexOf(x.Rule)).ThenBy(x => x.SubjectName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var finding in findings)
        {
            switch (finding.Rule)
            {
                case FindingRules.RefreshFailed or FindingRules.ScheduleOff:
                    if (Guid.TryParse(finding.SubjectId, out var modelId) && items.TryGetValue(modelId, out var model) && workspaces.TryGetValue(model.WorkspaceId, out var home))
                    {
                        Add(finding.Rule == FindingRules.RefreshFailed
                            ? new RefreshModel(home.Id, home.Name, model.Id, model.Name)
                            : new EnableRefreshSchedule(home.Id, home.Name, model.Id, model.Name), home.CustomerId);
                    }

                    break;

                case FindingRules.MissingStandard:
                    // What a customer should have, it should have in each environment it is in.
                    foreach (var (lacking, main) in finding.CustomerId is { } id ? facts.MainsOf(id).Select(x => (id, x)) : [])
                    {
                        var has = itemsByWorkspace[main.Id].Select(x => new CatalogKey(x.Name, x.Kind)).ToHashSet();
                        foreach (var key in facts.Expected.Of(lacking).Where(x => x.Kind != CatalogKind.SemanticModel && !has.Contains(x))
                            .OrderBy(x => x.Kind).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            if (!facts.Releases.TryGetValue(key, out var release))
                            {
                                unreleased.Add(key.Name);
                                continue;
                            }

                            Add(new PublishItem(ItemRef.Existing(main.Id), main.Name, key.Name, key.Kind, release.Id, release.Version, Replaces: false), lacking);
                            var reads = key.Kind == CatalogKind.PowerBiReport ? CatalogKind.SemanticModel : CatalogKind.PaginatedReport;
                            if (chooser.For(lacking, reads, main) is { } connection)
                            {
                                Add(new BindToConnection(ItemRef.Existing(main.Id), main.Name, null, key.Name, reads, ItemRef.Existing(connection.Id), connection.Name, connection.GatewayId), lacking);
                            }
                        }
                    }

                    break;

                case FindingRules.AccessDiffers:
                    if (Guid.TryParse(finding.SubjectId, out var workspaceId) && workspaces.TryGetValue(workspaceId, out var workspace))
                    {
                        var grants = facts.Access.GetValueOrDefault(workspace.Id, []);
                        var held = grants.Select(x => (x.PrincipalId, x.Role)).ToHashSet();
                        foreach (var grant in facts.UsualAccess.Where(x => !held.Contains((x.PrincipalId, x.Role))))
                        {
                            Add(new GrantAccess(ItemRef.Existing(workspace.Id), workspace.Name, grant.PrincipalId, grant.DisplayName, grant.Kind, grant.Role), workspace.CustomerId);
                        }

                        var usual = facts.UsualAccess.Select(x => (x.PrincipalId, x.Role)).ToHashSet();
                        if (grants.Any(x => !usual.Contains((x.PrincipalId, x.Role)))) extras++;
                    }

                    break;

                case FindingRules.NoConnection:
                    if (finding.CustomerId is { } without && mains.TryGetValue(without, out var named) && customers.TryGetValue(without, out var owner))
                    {
                        foreach (var template in templates)
                        {
                            var path = template.PathFor(owner.Name);
                            var name = named.Name + template.NamePattern;
                            if (path is null || ConnectionTemplates.Blanks(path).Count > 0)
                            {
                                // Where it points cannot be worked out, and a repair has nobody to ask.
                                blanks.Add(name);
                                continue;
                            }

                            Add(new CreateConnection(
                                name, template.Type, template.GatewayId, template.GatewayId is null ? null : facts.GatewayName(template.GatewayId), path, template.CredentialType,
                                template.PrivacyLevel), without);
                        }
                    }

                    break;

                case FindingRules.UnseenDataSource:
                    if (Guid.TryParse(finding.SubjectId, out var sourceId) && finding.CustomerId is { } reader)
                    {
                        foreach (var source in facts.ModelSources.Where(x => x.DatasourceId == sourceId))
                        {
                            if (!items.TryGetValue(source.ModelId, out var reading) || !workspaces.TryGetValue(reading.WorkspaceId, out var where)) continue;
                            var target = chooser.For(reader, CatalogKind.SemanticModel, where);
                            if (target is null) unpointable++;
                            else Add(new BindToConnection(ItemRef.Existing(where.Id), where.Name, reading.Id, reading.Name, reading.Kind, ItemRef.Existing(target.Id), target.Name, target.GatewayId), reader);
                        }
                    }

                    break;
            }
        }

        if (steps.Count == 0)
        {
            return PlanningResult.Invalid("rules", findings.Count == 0
                ? "There is no open finding of that kind to repair."
                : unreleased.Count > 0
                    ? $"Nothing can be repaired yet: the missing reports have no release uploaded ({OnboardingPlanner.Listed([.. unreleased])})."
                    : blanks.Count > 0
                        ? "Nothing can be repaired: where the missing connections point differs for every customer and is not known."
                        : "None of these findings can be repaired by a change. They need a person.");
        }

        if (unreleased.Count > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(unreleased.Count, "missing report has", "missing reports have")} no release uploaded and {(unreleased.Count == 1 ? "is" : "are")} not published: {OnboardingPlanner.Listed([.. unreleased])}.");
        }

        if (extras > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(extras, "workspace has", "workspaces have")} access the rest of the fleet lacks. A repair gives what is missing and never takes access away; review the extra on the Access screen.");
        }

        if (blanks.Count > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(blanks.Count, "connection is", "connections are")} not created, because part of where {(blanks.Count == 1 ? "it points" : "they point")} "
                + $"differs for every customer and is not known: {OnboardingPlanner.Listed(blanks)}.");
        }

        if (unpointable > 0)
        {
            notes.Add($"{OnboardingPlanner.Count(unpointable, "semantic model is", "semantic models are")} left as they are, because their customer has no connection to point them at.");
        }

        var acted = steps.Select(x => x.CustomerId).Distinct().Count(x => x is not null);
        notes.Add("A repair starts a refresh, switches a schedule on, publishes what is missing, gives missing access or points a model at its connection. It removes nothing.");

        var title = request.CustomerId is { } one && customers.TryGetValue(one, out var single)
            ? $"Repair {single.Name}"
            : $"Repair {OnboardingPlanner.Count(findings.Count, "finding", "findings")} across {OnboardingPlanner.Count(acted, "customer", "customers")}";
        return PlanningResult.Of(new PlanDraft(title, steps, notes));
    }
}
