using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Hosting;
using PbiOps.Simulator;

namespace PbiOps.Server.Changes;

/// <summary>
/// Decides whether embed tokens and exports can be asked for. Both are
/// requests that make Power BI do something, so on a real connection they go
/// with changes: open where the connection's owner allows changes, and for the
/// same workspaces only.
/// </summary>
internal sealed class HostActionsFactory(TimeProvider time, RealWrites real) : IHostActionsFactory
{
    public const string ReadOnlyReason =
        "This connection is read-only. An embed token or an export is a request that makes Power BI do something, so it is held back with changes. "
        + "An owner can allow changes on the System page.";

    public ChangeLock LockFor(Connection connection) =>
        connection.Kind == ConnectionKind.Simulator ? ChangeLock.Open : real.LockFor(connection, ReadOnlyReason);

    public Task<ChangeLock> LockForAsync(Connection connection, Guid workspaceId, CancellationToken cancellationToken) =>
        connection.Kind == ConnectionKind.Simulator
            ? Task.FromResult(ChangeLock.Open)
            : real.HostLockForAsync(connection, workspaceId, ReadOnlyReason, cancellationToken);

    public async Task<IHostActions?> TryCreateAsync(Connection connection, Guid workspaceId, CancellationToken cancellationToken)
    {
        if (connection.Kind == ConnectionKind.Simulator) return new SimulatedHostActions(time);
        return (await LockForAsync(connection, workspaceId, cancellationToken)).Locked ? null : await real.CreateHostActionsAsync(connection, cancellationToken);
    }
}
