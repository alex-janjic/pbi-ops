using System.Runtime.CompilerServices;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Usage;

namespace PbiOps.Simulator;

/// <summary>
/// Reads the demo fleet. It makes no network calls. Given the journal of what
/// plans did to the demo fleet, it reads the fleet with those changes made.
/// </summary>
public sealed class SimulatedFleetReader : IFleetReader
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<AppliedOperation>>>? _journal;
    private SimulatedEstate? _changed;
    private bool _loaded;

    /// <summary>The demo fleet as it starts out.</summary>
    public SimulatedFleetReader() { }

    /// <param name="journal">Reads the changes made to the demo fleet so far.</param>
    public SimulatedFleetReader(Func<CancellationToken, Task<IReadOnlyList<AppliedOperation>>> journal) => _journal = journal;

    public void Dispose() { }

    /// <summary>The changed estate, or null when nothing has been changed and the demo fleet can be read as it is.</summary>
    private async Task<SimulatedEstate?> ChangedAsync(CancellationToken cancellationToken)
    {
        if (_loaded || _journal is null) return _changed;
        var journal = await _journal(cancellationToken);
        _changed = journal.Count == 0 ? null : SimulatedEstate.Build(journal);
        _loaded = true;
        return _changed;
    }

    public Task<IReadOnlyList<CapabilityResult>> CheckAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<CapabilityResult> results =
            [.. Capability.All.Select(key => new CapabilityResult(key, CapabilityStatus.Ok, "Simulated."))];
        return Task.FromResult(results);
    }

    public async Task<IReadOnlyList<CapacityInfo>> GetCapacitiesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var changed = await ChangedAsync(cancellationToken);
        int Count(Guid capacityId) => changed?.Workspaces.Count(x => x.CapacityId == capacityId) ?? DemoFleet.WorkspaceCount(capacityId);

        return [.. DemoFleet.Capacities.Select(x => x with { WorkspaceCount = Count(x.Id) })];
    }

    public Task<IReadOnlyList<GatewayInfo>> GetGatewaysAsync(CancellationToken cancellationToken) =>
        Task.FromResult(DemoFleet.Gateways);

    public async Task<IReadOnlyList<DataConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken)
    {
        var changed = await ChangedAsync(cancellationToken);
        return
        [
            .. changed?.Connections ?? [.. DemoFleet.Connections(DemoFleet.Production.Id), .. DemoFleet.Connections(DemoFleet.Uat.Id)],
            .. DemoFleet.UnrelatedConnections(),
        ];
    }

    public async Task<EstateScan> ScanAsync(IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        // The demo's scan says who has access too, as Microsoft's does, and it agrees with the workspace list.
        var wanted = workspaceIds.ToHashSet();
        var access = new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>>();
        await foreach (var workspace in GetWorkspacesAsync([.. DemoFleet.Capacities.Select(x => x.Id)], cancellationToken))
        {
            if (wanted.Contains(workspace.Id)) access[workspace.Id] = workspace.Access;
        }

        return new EstateScan(await SourcesAsync(wanted, cancellationToken), access);
    }

    private async Task<IReadOnlyList<ModelDatasourceInfo>> SourcesAsync(HashSet<Guid> wanted, CancellationToken cancellationToken)
    {
        if (await ChangedAsync(cancellationToken) is { } changed) return [.. changed.Sources(wanted)];

        var models = new[] { DemoFleet.Production.Id, DemoFleet.Uat.Id }
            .SelectMany(DemoFleet.Workspaces)
            .Where(x => wanted.Contains(x.Id))
            .SelectMany(x => x.SemanticModels.Select(m => m.Id))
            .ToHashSet();

        return
        [
            .. new[] { DemoFleet.Production.Id, DemoFleet.Uat.Id }.SelectMany(DemoFleet.ModelDatasources).Where(x => models.Contains(x.SemanticModelId)),
        ];
    }

    public async Task<IReadOnlyList<RefreshInfo>> GetRefreshStatesAsync(IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken)
    {
        if (await ChangedAsync(cancellationToken) is { } changed) return [.. changed.Refreshes(capacityIds.ToHashSet())];
        return [.. capacityIds.Distinct().SelectMany(DemoFleet.RefreshStates)];
    }

    public async Task<IReadOnlyList<ReportViews>> GetReportViewsAsync(DateOnly day, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var wanted = workspaceIds.ToHashSet();
        var views = new List<ReportViews>();
        await foreach (var workspace in GetWorkspacesAsync([.. DemoFleet.Capacities.Select(x => x.Id)], cancellationToken))
        {
            if (wanted.Contains(workspace.Id)) views.AddRange(DemoFleet.Views(workspace, day));
        }

        return views;
    }

    public async Task<IReadOnlyList<SubscriptionInfo>> GetSubscriptionsAsync(Guid personId, CancellationToken cancellationToken)
    {
        var workspaces = new List<WorkspaceInfo>();
        await foreach (var workspace in GetWorkspacesAsync([.. DemoFleet.Capacities.Select(x => x.Id)], cancellationToken)) workspaces.Add(workspace);
        return [.. DemoFleet.Subscriptions(workspaces, personId)];
    }

    public async Task<byte[]> GetReportDefinitionAsync(Guid workspaceId, Guid reportId, CancellationToken cancellationToken)
    {
        await foreach (var workspace in GetWorkspacesAsync([.. DemoFleet.Capacities.Select(x => x.Id)], cancellationToken))
        {
            if (workspace.Id != workspaceId) continue;
            var report = workspace.Reports.FirstOrDefault(x => x.Id == reportId)
                ?? throw new ReportFileUnavailableException("Power BI has no such report any more. Import again.");
            return report.Kind == ReportKind.Paginated
                ? DemoFleet.Definition(report.Name)
                : throw new ReportFileUnavailableException("Only a paginated report's definition can be had. A Power BI file can carry a customer's data.");
        }

        throw new ReportFileUnavailableException("That workspace is outside the connection's scope.");
    }

    public async IAsyncEnumerable<WorkspaceInfo> GetWorkspacesAsync(
        IReadOnlyCollection<Guid> capacityIds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var changed = await ChangedAsync(cancellationToken);

        foreach (var capacityId in capacityIds.Distinct())
        {
            var workspaces = changed is null
                ? DemoFleet.Workspaces(capacityId)
                : changed.Workspaces.Where(x => x.CapacityId == capacityId).Select(x => x.ToInfo());

            foreach (var workspace in workspaces)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return workspace;
            }

            // Hand control back between capacities so a long read stays cancellable and fair.
            await Task.Yield();
        }
    }
}
