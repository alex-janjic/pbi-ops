using PbiOps.Core.Catalog;

namespace PbiOps.Core.Changes;

/// <param name="PlanId">The rollout to take back.</param>
/// <param name="FallbackReleaseId">The release to publish where what was there before is not known. Null to leave those customers as they are.</param>
/// <param name="RemoveAdded">True to remove the report from customers that got it for the first time through the rollout. They are left alone otherwise.</param>
public sealed record RollbackRequest(Guid? PlanId, Guid? FallbackReleaseId = null, bool? RemoveAdded = null);

/// <summary>
/// Writes the plan that takes a rollout back. PBI-Ops keeps no copy of what a
/// rollout overwrites, so going back means publishing again the release each
/// customer had before, as far as an earlier plan published it. Where the
/// earlier copy came from somewhere else there is no file to put back: those
/// customers are left as they are unless a release is named for them.
///
/// A report the rollout gave a customer for the first time stays, unless
/// removing it is asked for. Nothing is removed unasked.
/// </summary>
public static class RollbackPlanner
{
    /// <param name="rollout">The rollout, with its steps. Null when there is no such plan.</param>
    /// <param name="releases">The releases that still exist, by ID. A deleted release cannot be published again.</param>
    public static PlanningResult Plan(PlanningFacts facts, ChangePlan? rollout, IReadOnlyDictionary<Guid, Release> releases, RollbackRequest request)
    {
        if (Refusal(rollout) is { } refusal) return PlanningResult.Invalid("planId", refusal);

        var done = rollout!.Steps.Where(x => x.Status == ChangeStepStatus.Done && x.Operation is PublishItem)
            .OrderBy(x => x.CustomerName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Ordinal).ToList();
        var first = (PublishItem)done[0].Operation;
        var key = new CatalogKey(first.ItemName, first.Kind);

        Release? fallback = null;
        if (request.FallbackReleaseId is { } fallbackId)
        {
            if (!releases.TryGetValue(fallbackId, out fallback) || fallback.Name != key.Name || fallback.Kind != key.Kind)
            {
                return PlanningResult.Invalid("fallbackReleaseId", "Choose a release of the same report.");
            }

            if (fallback.Id == first.ReleaseId)
            {
                return PlanningResult.Invalid("fallbackReleaseId", "That is the release being rolled back. Choose an earlier one.");
            }
        }

        var all = facts.Publications ?? [];
        var workspaces = facts.Workspaces.ToDictionary(x => x.Id);
        var itemsByWorkspace = facts.Items.ToLookup(x => x.WorkspaceId);
        var bindings = new ConnectionChooser(facts);
        // An interactive report brings its semantic model, and it is the model that reads the data.
        var reads = key.Kind == CatalogKind.PowerBiReport ? CatalogKind.SemanticModel : CatalogKind.PaginatedReport;

        var steps = new List<StepDraft>();
        var back = new HashSet<string>();
        var viaFallback = new List<string>();
        var unknown = new List<string>();
        var left = new List<string>();
        var removed = new List<string>();
        var notFound = new List<string>();
        var newer = 0;
        var gone = 0;

        foreach (var step in done)
        {
            var publish = (PublishItem)step.Operation;
            var who = step.CustomerName ?? publish.WorkspaceName;
            if (publish.Workspace.Id is not { } workspaceId || !workspaces.TryGetValue(workspaceId, out var workspace))
            {
                gone++;
                continue;
            }

            // A later plan may have published something else there since. That is not this rollout's to undo.
            var mine = all.FirstOrDefault(x => x.PlanId == rollout.Id && x.Ordinal == step.Ordinal);
            if (Publications.Latest(all, workspaceId, key) is { } latest && latest.PlanId != rollout.Id)
            {
                newer++;
                continue;
            }

            void Add(FleetOperation operation) => steps.Add(new StepDraft(operation, step.CustomerId, step.CustomerName));

            if (!publish.Replaces)
            {
                if (request.RemoveAdded != true)
                {
                    left.Add(who);
                    continue;
                }

                var here = itemsByWorkspace[workspaceId].Where(x => x.Name == key.Name && (x.Kind == key.Kind || x.Kind == reads)).ToList();
                if (here.All(x => x.Kind != key.Kind))
                {
                    notFound.Add(who);
                    continue;
                }

                // The report first, then the model that came with it.
                foreach (var item in here.OrderBy(x => x.Kind == CatalogKind.SemanticModel ? 1 : 0))
                {
                    Add(new DeleteItem(workspaceId, workspace.Name, item.Id, item.Name, item.Kind));
                }

                removed.Add(who);
                continue;
            }

            var before = mine is null ? null : Publications.Before(all, mine);
            var known = before is not null && releases.ContainsKey(before.ReleaseId);
            var target = known ? releases[before!.ReleaseId] : fallback;
            if (target is null)
            {
                unknown.Add(who);
                continue;
            }

            Add(new PublishItem(ItemRef.Existing(workspaceId), workspace.Name, key.Name, key.Kind, target.Id, target.Version, Replaces: true));
            if (step.CustomerId is { } customerId && bindings.For(customerId, reads) is { } connection)
            {
                var existing = itemsByWorkspace[workspaceId].FirstOrDefault(x => x.Name == key.Name && x.Kind == reads);
                Add(new BindToConnection(
                    ItemRef.Existing(workspaceId), workspace.Name, existing?.Id, key.Name, reads, ItemRef.Existing(connection.Id), connection.Name, connection.GatewayId));
            }

            back.Add(who);
            if (!known) viaFallback.Add(who);
        }

        static string Count(int count, string one, string many) => OnboardingPlanner.Count(count, one, many);
        var notes = new List<string>();

        if (viaFallback.Count > 0)
        {
            notes.Add($"For {Count(viaFallback.Count, "customer", "customers")} what was there before this rollout was not published by PBI-Ops, so it is not known. "
                + $"{(viaFallback.Count == 1 ? "It gets" : "They get")} release {fallback!.Version}, as asked: {OnboardingPlanner.Listed(viaFallback)}.");
        }

        if (unknown.Count > 0)
        {
            notes.Add($"{Count(unknown.Count, "customer is", "customers are")} left as {(unknown.Count == 1 ? "it is" : "they are")}: what {(unknown.Count == 1 ? "it" : "they")} had before this rollout was not published by PBI-Ops, "
                + $"so there is no file to put back: {OnboardingPlanner.Listed(unknown)}. To publish a release there all the same, write this plan again and choose one.");
        }

        if (left.Count > 0)
        {
            notes.Add($"{Count(left.Count, "customer", "customers")} got this report for the first time through the rollout. It is left in place: {OnboardingPlanner.Listed(left)}. "
                + "Write this plan again and ask for it to be removed, to take it away.");
        }

        if (removed.Count > 0)
        {
            notes.Add($"For {Count(removed.Count, "customer", "customers")} the report is removed, because the rollout was the first to give it to {(removed.Count == 1 ? "it" : "them")}: {OnboardingPlanner.Listed(removed)}.");
        }

        if (notFound.Count > 0)
        {
            notes.Add($"For {Count(notFound.Count, "customer", "customers")} the report the rollout added was not in the last import, so it cannot be removed yet: {OnboardingPlanner.Listed(notFound)}. Import again, then write this plan again.");
        }

        if (newer > 0)
        {
            notes.Add($"{Count(newer, "customer has", "customers have")} had another release published by a later plan and {(newer == 1 ? "is" : "are")} left alone.");
        }

        if (gone > 0)
        {
            notes.Add($"{Count(gone, "workspace", "workspaces")} the rollout published to {(gone == 1 ? "is" : "are")} no longer there and {(gone == 1 ? "is" : "are")} left out.");
        }

        if (steps.Count == 0)
        {
            return PlanningResult.Invalid("planId", notes.Count > 0 ? $"There is nothing to roll back. {notes[0]}" : "There is nothing to roll back.");
        }

        notes.Add("PBI-Ops keeps no copy of what a rollout replaces. Going back means publishing an earlier release again, "
            + "so a report that was changed by hand before the rollout does not get those changes back.");

        var customers = back.Count + removed.Count;
        return PlanningResult.Of(new PlanDraft($"Roll back {key.Name} {first.Version} for {Count(customers, "customer", "customers")}", steps, notes));
    }

    /// <summary>Why this plan cannot be rolled back, in a sentence. Null when it can.</summary>
    public static string? Refusal(ChangePlan? rollout) => rollout switch
    {
        null => "No such plan.",
        { Kind: not PlanKind.Rollout } => "Only a rollout can be rolled back.",
        { Status: PlanStatus.Draft } => "This rollout has not been applied, so there is nothing to roll back.",
        { Status: PlanStatus.Running } => "This rollout is running. Stop it first.",
        { Status: PlanStatus.Paused or PlanStatus.Failed } => "This rollout could still go on. Cancel it first, so it does not carry on after it is rolled back.",
        _ when !rollout.Steps.Any(x => x.Status == ChangeStepStatus.Done && x.Operation is PublishItem) => "This rollout published nothing, so there is nothing to roll back.",
        _ => null,
    };
}
