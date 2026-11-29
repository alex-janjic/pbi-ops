namespace PbiOps.Core.Changes;

/// <summary>
/// A workspace PBI-Ops itself created in a real Power BI estate. While
/// changes are limited to what PBI-Ops created, these are the only
/// workspaces a plan may act in; everything that was there before is refused.
/// </summary>
public sealed class ManagedWorkspace
{
    public const int MaximumNameLength = 400;

    private ManagedWorkspace()
    {
    }

    public Guid ConnectionId { get; private set; }

    /// <summary>The workspace's ID in Power BI.</summary>
    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = "";

    public DateTimeOffset CreatedAt { get; private set; }

    public static ManagedWorkspace Create(Guid connectionId, Guid workspaceId, string name, DateTimeOffset now) => new()
    {
        ConnectionId = connectionId,
        WorkspaceId = workspaceId,
        Name = name.Length <= MaximumNameLength ? name : name[..MaximumNameLength],
        CreatedAt = now,
    };
}
