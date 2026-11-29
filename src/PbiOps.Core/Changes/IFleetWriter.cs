using PbiOps.Core.Connections;

namespace PbiOps.Core.Changes;

/// <summary>What carrying out one operation produced.</summary>
/// <param name="CreatedId">The ID of what was created, or of what was already there, when the operation makes sure something exists.</param>
public sealed record OperationOutcome(Guid? CreatedId = null);

/// <summary>
/// A credential for a connection that a plan creates. It is given when the plan is applied, lives
/// in memory for that run only, and is never written to the database, the plan or a log.
/// </summary>
public sealed record ConnectionCredential(string Username, string Password)
{
    // A record prints its members; this one must not.
    public override string ToString() => "ConnectionCredential { *** }";
}

/// <summary>
/// The only way PBI-Ops changes a Power BI estate. It mirrors
/// <see cref="Fleet.IFleetReader"/>, which cannot change anything: reading and
/// writing are separate on purpose, and the server is only ever given a writer
/// for an estate it is allowed to change.
/// </summary>
public interface IFleetWriter : IDisposable
{
    /// <summary>
    /// Carries out one operation. Every reference in it is already resolved to an ID.
    /// Doing the same operation twice must leave the estate as doing it once does.
    /// </summary>
    /// <param name="credential">For <see cref="CreateConnection"/>: the credential of the new connection.</param>
    /// <exception cref="ChangeFailedException">It could not be done. The message is a sentence for the operator.</exception>
    /// <exception cref="TransientChangeException">It could not be done right now and is worth trying again.</exception>
    Task<OperationOutcome> ApplyAsync(FleetOperation operation, ConnectionCredential? credential, CancellationToken cancellationToken);
}

/// <summary>Whether a connection's estate may be changed, and if not, why.</summary>
/// <param name="Reason">Why changes are locked, in a sentence. Null when they are not.</param>
/// <param name="Limit">When changes are open but not for everything: what they are limited to, in a sentence.</param>
/// <param name="Confirm">True where applying a plan must be confirmed by typing what it changes: in a real estate.</param>
public sealed record ChangeLock(bool Locked, string? Reason, string? Limit = null, bool Confirm = false)
{
    public static ChangeLock Open { get; } = new(false, null);
}

/// <summary>Builds the writer for a connection, where one is allowed to exist.</summary>
public interface IFleetWriterFactory
{
    ChangeLock LockFor(Connection connection);

    /// <summary>
    /// Why these operations cannot be carried out although the connection is open, in a sentence: for
    /// example because one of them acts in a workspace that may not be changed. Null when they can.
    /// </summary>
    Task<string?> RefusalAsync(Connection connection, IReadOnlyList<FleetOperation> operations, CancellationToken cancellationToken);

    /// <summary>Null when the connection's estate is locked. There is then no object in the process that could change it.</summary>
    Task<IFleetWriter?> TryCreateAsync(Connection connection, CancellationToken cancellationToken);
}

/// <summary>An operation could not be carried out. The message is a sentence an operator can act on.</summary>
public sealed class ChangeFailedException(string message, int? status = null) : Exception(message)
{
    /// <summary>The HTTP status Power BI answered with, when the failure is its answer. Null when PBI-Ops stopped it itself.</summary>
    public int? Status { get; } = status;
}

/// <summary>An operation could not be carried out right now, for example because the service is busy.</summary>
public sealed class TransientChangeException(string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>An operation that was carried out, as the simulator remembers it.</summary>
public sealed record AppliedOperation(FleetOperation Operation, DateTimeOffset At);

/// <summary>
/// Where the simulator keeps the changes made to its demo fleet. The demo fleet
/// itself is fixed; what a plan did to it is replayed on top when it is read.
/// </summary>
public interface IOperationJournal
{
    Task<IReadOnlyList<AppliedOperation>> ReadAsync(Guid connectionId, CancellationToken cancellationToken);

    Task AppendAsync(Guid connectionId, AppliedOperation operation, CancellationToken cancellationToken);
}
