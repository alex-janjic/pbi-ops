using PbiOps.Core.Catalog;

namespace PbiOps.Core.Changes;

public enum RolloutTarget
{
    /// <summary>Only customers that have the item already: an update.</summary>
    CustomersWithIt,

    /// <summary>Every customer: an update for those that have it, and the item for those that lack it.</summary>
    EveryCustomer,

    /// <summary>
    /// The customers that should have it, and those that have it already. For a standard item that is every
    /// customer; for an item in a pack it is the customers given the pack.
    /// </summary>
    CustomersThatShouldHaveIt,
}

/// <param name="ReleaseId">The release to publish.</param>
/// <param name="FirstWave">How many customers get it first, before anyone else.</param>
/// <param name="WaveSize">How many customers are in each wave after the first.</param>
/// <param name="PauseAfterFirstWave">True to stop after the first wave until an operator continues.</param>
/// <param name="CustomerId">Only this customer, whether or not it has the item already. Null for the customers the target names.</param>
/// <param name="Environment">The environment it goes to. Needed when customers live in more than one; a release then goes to one environment at a time.</param>
public sealed record RolloutRequest(
    Guid? ReleaseId, RolloutTarget? Target, int? FirstWave, int? WaveSize, bool? PauseAfterFirstWave, Guid? CustomerId = null,
    string? Environment = null);

/// <summary>
/// Writes the plan that publishes one release to the fleet, a wave at a time:
/// a few customers first, then the rest in groups, stopping if a wave fails.
/// </summary>
public static class RolloutPlanner
{
    public const int DefaultFirstWave = 1;
    public const int DefaultWaveSize = 25;
    public const int MaximumWaveSize = 1000;

    public static PlanningResult Plan(PlanningFacts facts, Release? release, RolloutRequest request)
    {
        if (release is null) return PlanningResult.Invalid("releaseId", "No such release.");

        var errors = new Dictionary<string, string[]>();
        var first = request.FirstWave ?? DefaultFirstWave;
        var size = request.WaveSize ?? DefaultWaveSize;
        if (first is < 1 or > MaximumWaveSize) errors["firstWave"] = [$"Use a number from 1 to {MaximumWaveSize:N0}."];
        if (size is < 1 or > MaximumWaveSize) errors["waveSize"] = [$"Use a number from 1 to {MaximumWaveSize:N0}."];
        if (request.CustomerId is { } one && !facts.Customers.Any(x => x.Id == one)) errors["customerId"] = ["No such customer."];

        // Where customers live in several environments, a release goes to one of them at a time: that is what makes promoting it possible.
        var environment = facts.Environments.FirstOrDefault(x => string.Equals(x, request.Environment?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (facts.SeveralEnvironments && environment is null)
        {
            errors["environment"] = [string.IsNullOrWhiteSpace(request.Environment)
                ? $"Say which environment it goes to: {string.Join(", ", facts.Environments)}."
                : $"There is no environment called {request.Environment!.Trim()}. Choose one of {string.Join(", ", facts.Environments)}."];
        }
        else if (!facts.SeveralEnvironments && !string.IsNullOrWhiteSpace(request.Environment) && environment is null)
        {
            errors["environment"] = [$"There is no environment called {request.Environment.Trim()}."];
        }

        if (errors.Count > 0) return PlanningResult.Invalid(errors);
        var where = facts.SeveralEnvironments ? $" in {environment}" : "";

        var key = new CatalogKey(release.Name, release.Kind);
        // One named customer gets the item whether or not it has it: naming it is the choice.
        var target = request.CustomerId is null ? request.Target ?? RolloutTarget.CustomersWithIt : RolloutTarget.EveryCustomer;
        var mains = facts.Mains(environment);
        var itemsByWorkspace = facts.Items.ToLookup(x => x.WorkspaceId);

        // Who should have it: everyone for a standard item, the customers given a pack that holds it otherwise.
        var standard = facts.Standard.Contains(key);
        var given = facts.Expected.OnlyFor(key);
        bool Should(Guid customerId) => standard || (given?.Contains(customerId) ?? false);

        var bindings = new ConnectionChooser(facts);
        var steps = new List<StepDraft>();
        var notes = new List<string>();
        var added = 0;
        var notGiven = 0;
        var unbound = new List<string>();
        var index = 0;

        foreach (var customer in facts.Customers.Where(x => request.CustomerId is null || x.Id == request.CustomerId).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!mains.TryGetValue(customer.Id, out var workspace)) continue;
            var has = itemsByWorkspace[workspace.Id].Any(x => x.Name == key.Name && x.Kind == key.Kind);
            if (!has && target == RolloutTarget.CustomersWithIt) continue;
            if (!has && target == RolloutTarget.CustomersThatShouldHaveIt && !Should(customer.Id)) continue;
            if (!has && given is not null && !given.Contains(customer.Id)) notGiven++;

            // The first customers go alone; the rest follow in equal groups.
            var wave = index < first ? 1 : 2 + (index - first) / size;
            index++;
            if (!has) added++;

            steps.Add(new StepDraft(
                new PublishItem(ItemRef.Existing(workspace.Id), workspace.Name, key.Name, key.Kind, release.Id, release.Version, Replaces: has),
                customer.Id, customer.Name, wave));

            // An interactive report brings its semantic model, and it is the model that reads the data.
            var reads = key.Kind == CatalogKind.PowerBiReport ? CatalogKind.SemanticModel : CatalogKind.PaginatedReport;
            if (bindings.For(customer.Id, reads, workspace) is { } connection)
            {
                var existing = itemsByWorkspace[workspace.Id].FirstOrDefault(x => x.Name == key.Name && x.Kind == reads);
                steps.Add(new StepDraft(
                    new BindToConnection(ItemRef.Existing(workspace.Id), workspace.Name, existing?.Id, key.Name, reads, ItemRef.Existing(connection.Id), connection.Name, connection.GatewayId),
                    customer.Id, customer.Name, wave));
            }
            else
            {
                unbound.Add(customer.Name);
            }
        }

        if (index == 0)
        {
            if (request.CustomerId is not null) return PlanningResult.Invalid("customerId", $"That customer has no workspace{where} to publish to.");
            return PlanningResult.Invalid("target", target switch
            {
                RolloutTarget.CustomersWithIt => $"No customer has this item{where}, so there is nothing to update. Roll it out to one customer or to every customer instead.",
                RolloutTarget.CustomersThatShouldHaveIt when given is not null =>
                    "No customer has this item, and none was given a pack that holds it. Give the pack to a customer first, or roll it out to one customer.",
                RolloutTarget.CustomersThatShouldHaveIt =>
                    "No customer has this item, and it is neither standard nor in a pack, so nobody is expected to have it. Roll it out to one customer or to every customer instead.",
                _ => $"There are no customers with a workspace{where} to publish to.",
            });
        }

        if (added > 0)
        {
            // When nobody in the plan had it, there are no others to speak of.
            notes.Add($"{OnboardingPlanner.Count(added, "customer gets", "customers get")} this item for the first time."
                + (added < index ? " The others have it replaced." : ""));
        }

        if (notGiven > 0)
        {
            // Publishing a pack's report to a customer does not give it the pack; it would show as a finding afterwards.
            notes.Add($"This item is in a pack, and {OnboardingPlanner.Count(notGiven, "customer that gets", "customers that get")} it for the first time "
                + $"{(notGiven == 1 ? "was" : "were")} not given that pack. Give {(notGiven == 1 ? "it" : "them")} the pack too, or it shows as an item from a pack {(notGiven == 1 ? "it was" : "they were")} not given.");
        }

        if (unbound.Count > 0)
        {
            notes.Add($"For {OnboardingPlanner.Count(unbound.Count, "customer", "customers")} it is published without being pointed at a connection, "
                + $"because it could not be told which of their connections it uses: {OnboardingPlanner.Listed(unbound)}.");
        }

        var without = facts.Customers.Count(x => !mains.ContainsKey(x.Id));
        // Where there are several environments, a customer that is not in this one is simply not in it.
        if (without > 0 && target == RolloutTarget.EveryCustomer && request.CustomerId is null && !facts.SeveralEnvironments)
        {
            notes.Add($"{OnboardingPlanner.Count(without, "customer has", "customers have")} no workspace and {(without == 1 ? "is" : "are")} left out.");
        }

        var waves = steps.Max(x => x.Wave);
        notes.Add(waves == 1
            ? "Everyone is in one wave. If a step fails, that customer's remaining steps are skipped and the plan stops at the end."
            : $"It goes out in {waves:N0} waves. If a step fails in a wave, that customer's remaining steps are skipped, the wave finishes and the rollout stops before the next one.");

        return PlanningResult.Of(new PlanDraft(
            $"Roll out {release.Name} {release.Version} to {OnboardingPlanner.Count(index, "customer", "customers")}{where}", steps, notes));
    }
}

/// <summary>
/// Works out which of a customer's connections an item should read through:
/// the one its semantic models already use, or else the one made the way the
/// fleet's connections for that kind of item are made.
/// </summary>
public sealed class ConnectionChooser
{
    private readonly PlanningFacts _facts;
    private readonly ILookup<Guid, PlanConnection> _byCustomer;
    private readonly Dictionary<Guid, Guid> _usedByModels;
    private readonly Dictionary<Guid, Guid> _usedInWorkspace;
    private readonly ConnectionTemplate? _forModels;
    private readonly ConnectionTemplate? _forPaginated;
    private readonly bool _modelsDecided;

    public ConnectionChooser(PlanningFacts facts)
    {
        _facts = facts;
        _byCustomer = facts.Connections.SelectMany(x => x.CustomerIds.Select(id => (id, x))).ToLookup(x => x.id, x => x.x);

        // For each customer, the connection most of its models read from.
        var workspaceCustomer = facts.Workspaces.Where(x => x.CustomerId is not null).ToDictionary(x => x.Id, x => x.CustomerId!.Value);
        var modelCustomer = facts.Items.Where(x => x.Kind == CatalogKind.SemanticModel && workspaceCustomer.ContainsKey(x.WorkspaceId))
            .ToDictionary(x => x.Id, x => workspaceCustomer[x.WorkspaceId]);
        var visible = facts.Connections.Select(x => x.Id).ToHashSet();
        _usedByModels = facts.ModelSources.Where(x => modelCustomer.ContainsKey(x.ModelId) && visible.Contains(x.DatasourceId))
            .GroupBy(x => modelCustomer[x.ModelId])
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.DatasourceId).OrderByDescending(d => d.Count()).First().Key);

        // And the same for each workspace, for a customer whose environments each read through their own.
        var modelWorkspace = facts.Items.Where(x => x.Kind == CatalogKind.SemanticModel).ToDictionary(x => x.Id, x => x.WorkspaceId);
        _usedInWorkspace = facts.ModelSources.Where(x => modelWorkspace.ContainsKey(x.ModelId) && visible.Contains(x.DatasourceId))
            .GroupBy(x => modelWorkspace[x.ModelId])
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.DatasourceId).OrderByDescending(d => d.Count()).First().Key);

        var choice = BindingChoice.Resolve(ConnectionTemplates.For(facts), facts.Binding);
        _forModels = choice.Models;
        _forPaginated = choice.Paginated;
        _modelsDecided = choice.ModelsDecided;
    }

    /// <param name="workspace">The workspace the item is in. Where customers live in several environments, only that environment's connections are the customer's there.</param>
    public PlanConnection? For(Guid customerId, CatalogKind reads, PlanWorkspace? workspace = null)
    {
        var own = _byCustomer[customerId].ToList();
        Guid? used = _usedByModels.TryGetValue(customerId, out var most) ? most : null;

        if (workspace is not null && _facts.SeveralEnvironments)
        {
            // A customer in UAT and in production has connections for each. Those named after this environment's
            // workspace, or read through by its models, are this environment's; the others never are.
            var main = workspace;
            used = main is not null && _usedInWorkspace.TryGetValue(main.Id, out var here) ? here : null;
            own = main is null ? [] : [.. own.Where(x => x.Id == used || Connections.ConnectionNaming.IsNamedAfter(x.Name, main.Name))];
        }

        // Unless the operator ruled otherwise, a customer's models stay on the connection they already use.
        if (reads == CatalogKind.SemanticModel && !_modelsDecided && used is not null && own.FirstOrDefault(x => x.Id == used) is { } current)
        {
            return current;
        }

        var template = reads == CatalogKind.SemanticModel ? _forModels : _forPaginated;
        return template is null
            ? null
            : own.FirstOrDefault(x => string.Equals(x.NamePattern, template.NamePattern, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Type, template.Type, StringComparison.OrdinalIgnoreCase));
    }
}
