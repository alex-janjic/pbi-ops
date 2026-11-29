namespace PbiOps.Writes;

/// <summary>
/// What a writer may touch: the capacities in scope, the workspaces imported
/// from them, and the gateways those workspaces use. A request that names
/// anything else is refused before it is sent. A workspace the writer itself
/// creates is admitted when it is created.
/// </summary>
public sealed class WriteScope(IEnumerable<Guid> capacityIds, IEnumerable<Guid> workspaceIds, IEnumerable<Guid> gatewayIds)
{
    /// <summary>
    /// True when only workspaces PBI-Ops created may be changed. A workspace that is found under the name
    /// a plan wants to create is then never taken over unless it is already in scope.
    /// </summary>
    public bool OnlyOwnWorkspaces { get; init; }

    /// <summary>Told the moment a workspace has been created, before anything else is done with it.</summary>
    public Func<Guid, string, CancellationToken, Task>? WorkspaceCreated { get; init; }

    /// <summary>Told once a workspace has been deleted.</summary>
    public Func<Guid, CancellationToken, Task>? WorkspaceDeleted { get; init; }

    private readonly HashSet<Guid> _capacities = [.. capacityIds];
    private readonly HashSet<Guid> _workspaces = [.. workspaceIds];
    private readonly HashSet<Guid> _gateways = [.. gatewayIds];
    private readonly Lock _lock = new();

    public bool AllowsCapacity(Guid capacityId) => _capacities.Contains(capacityId);

    public bool AllowsGateway(Guid gatewayId) => _gateways.Contains(gatewayId);

    public bool AllowsWorkspace(Guid workspaceId)
    {
        lock (_lock) return _workspaces.Contains(workspaceId);
    }

    /// <summary>Lets the writer go on working in a workspace it has just created.</summary>
    internal void Admit(Guid workspaceId)
    {
        lock (_lock) _workspaces.Add(workspaceId);
    }
}
