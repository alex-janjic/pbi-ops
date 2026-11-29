using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Simulator;

namespace PbiOps.Server.Changes;

/// <summary>
/// Decides whether a connection's estate may be changed. The demo fleet always
/// may: it lives on this machine. For a real tenant the connection's owner
/// decides, within what the server was started with; see <see cref="RealWrites"/>.
/// A connection that is read-only gets no writer at all.
/// </summary>
internal sealed class FleetWriterFactory(IOperationJournal journal, TimeProvider time, IConfiguration configuration, RealWrites real) : IFleetWriterFactory
{
    public const string ReadOnlyReason =
        "This connection is read-only. PBI-Ops writes the plan and shows exactly what it would do, but does not carry it out. "
        + "An owner can allow changes on the System page.";

    private readonly TimeSpan _stepDelay = TimeSpan.FromMilliseconds(Math.Clamp(configuration.GetValue("Simulator:StepDelayMs", 0), 0, 5000));

    public ChangeLock LockFor(Connection connection) =>
        connection.Kind == ConnectionKind.Simulator ? ChangeLock.Open : real.LockFor(connection, ReadOnlyReason);

    public Task<string?> RefusalAsync(Connection connection, IReadOnlyList<FleetOperation> operations, CancellationToken cancellationToken) =>
        connection.Kind == ConnectionKind.Simulator || LockFor(connection).Locked
            ? Task.FromResult<string?>(null)
            : real.RefusalAsync(connection, operations, cancellationToken);

    public async Task<IFleetWriter?> TryCreateAsync(Connection connection, CancellationToken cancellationToken)
    {
        if (connection.Kind == ConnectionKind.Simulator) return new SimulatedFleetWriter(journal, connection.Id, time, _stepDelay);
        return LockFor(connection).Locked ? null : await real.CreateWriterAsync(connection, cancellationToken);
    }
}
