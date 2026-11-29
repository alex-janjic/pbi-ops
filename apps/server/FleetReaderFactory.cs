using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.PowerBi;
using PbiOps.PowerBi.Http;
using PbiOps.Simulator;

namespace PbiOps.Server;

/// <summary>Picks the reader for a connection. A real connection always gets the guarded pipeline.</summary>
internal sealed class FleetReaderFactory(
    ConnectionCredentials credentials, IRequestLedger ledger, TimeProvider time, MicrosoftHttpOptions options, IOperationJournal journal) : IFleetReaderFactory
{
    public IFleetReader Create(Connection connection, IReadOnlyCollection<Guid>? workspaceIds = null)
    {
        if (connection.Kind == ConnectionKind.Simulator)
        {
            // The demo fleet, with whatever plans have done to it.
            return new SimulatedFleetReader(cancellationToken => journal.ReadAsync(connection.Id, cancellationToken));
        }

        // Only the capacities the operator chose can be read. Until they choose, nothing scoped can pass.
        // Workspaces come into scope once they are imported, so the scanner can be asked about them by ID.
        var scope = new ReadScope(connection.Scope.Select(x => x.CapacityId), workspaceIds ?? []);
        return new PowerBiFleetReader(credentials.For(connection), scope, MicrosoftHttp.CreateHandler(scope, ledger.For(connection.Id), time, options));
    }
}
