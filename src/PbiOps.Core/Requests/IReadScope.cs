namespace PbiOps.Core.Requests;

/// <summary>
/// What a connection is allowed to read. Requests that name a capacity or a
/// workspace outside it are refused before they are sent.
/// </summary>
public interface IReadScope
{
    bool AllowsCapacity(Guid capacityId);

    bool AllowsWorkspace(Guid workspaceId);
}

public sealed class ReadScope(IEnumerable<Guid> capacityIds, IEnumerable<Guid> workspaceIds) : IReadScope
{
    private readonly HashSet<Guid> _capacities = [.. capacityIds];
    private readonly HashSet<Guid> _workspaces = [.. workspaceIds];

    /// <summary>Nothing is in scope yet: only requests that name no capacity or workspace can pass.</summary>
    public static ReadScope None { get; } = new([], []);

    public bool AllowsCapacity(Guid capacityId) => _capacities.Contains(capacityId);

    public bool AllowsWorkspace(Guid workspaceId) => _workspaces.Contains(workspaceId);
}
