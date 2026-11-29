namespace PbiOps.Data;

/// <summary>
/// Which tenant the work in this scope is for. A tenant is one connection to Power BI, with everything imported through it
/// and everything decided about it. Every query of tenant data is filtered to it, and everything saved belongs to it.
///
/// Null means no tenant is chosen: nothing is filtered. That is how the server finds the work of every tenant, such as
/// webhook deliveries that are due, and how a fresh installation runs before anything is connected. Work for one tenant
/// always chooses it first.
/// </summary>
public sealed class TenantContext
{
    public Guid? ConnectionId { get; private set; }

    public void Use(Guid? connectionId) => ConnectionId = connectionId;
}
