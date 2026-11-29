using PbiOps.Core.Changes;

namespace PbiOps.Simulator;

/// <summary>
/// Changes the demo fleet. It makes no network calls: every change is checked
/// against the simulated estate, written to the journal and there on the next
/// import. This is the only writer the server is ever given.
/// </summary>
public sealed class SimulatedFleetWriter(IOperationJournal journal, Guid connectionId, TimeProvider time, TimeSpan stepDelay) : IFleetWriter
{
    private SimulatedEstate? _estate;

    public void Dispose() { }

    public async Task<OperationOutcome> ApplyAsync(FleetOperation operation, ConnectionCredential? credential, CancellationToken cancellationToken)
    {
        // Built once for the life of the writer, which is one run of one plan.
        _estate ??= SimulatedEstate.Build(await journal.ReadAsync(connectionId, cancellationToken));

        // Real changes take a moment each. A short pause keeps a demo rollout watchable.
        if (stepDelay > TimeSpan.Zero) await Task.Delay(stepDelay, time, cancellationToken);

        var at = time.GetUtcNow();
        var createdId = _estate.Apply(operation, at);
        await journal.AppendAsync(connectionId, new AppliedOperation(operation, at), cancellationToken);
        return new OperationOutcome(createdId);
    }
}
