using Azure.Core;
using PbiOps.Core.Changes;
using PbiOps.Core.Hosting;
using PbiOps.Core.Requests;

namespace PbiOps.PowerBi;

/// <summary>
/// What a writer may touch, as the server decides it. The write assembly turns
/// this into the scope its guard checks every request against.
/// </summary>
/// <param name="CapacityIds">The capacities a new workspace may be put on.</param>
/// <param name="WorkspaceIds">The workspaces that may be changed.</param>
/// <param name="GatewayIds">The gateways connections may be created on and bound to.</param>
/// <param name="OnlyOwnWorkspaces">
/// True when only workspaces PBI-Ops created may be changed. A workspace that exists already under the
/// name a plan wants to create is then left alone unless it is one of <paramref name="WorkspaceIds"/>.
/// </param>
/// <param name="WorkspaceCreated">Told the moment a workspace has been created, before anything else is done with it, so it is on record.</param>
/// <param name="WorkspaceDeleted">Told once a workspace has been deleted.</param>
public sealed record WritePermit(
    IReadOnlyCollection<Guid> CapacityIds,
    IReadOnlyCollection<Guid> WorkspaceIds,
    IReadOnlyCollection<Guid> GatewayIds,
    bool OnlyOwnWorkspaces,
    Func<Guid, string, CancellationToken, Task>? WorkspaceCreated = null,
    Func<Guid, CancellationToken, Task>? WorkspaceDeleted = null);

/// <summary>
/// The door into the write assembly, as the rest of the product sees it: a
/// permit goes in, and what comes out can act only within it.
/// </summary>
public interface IWriteAssembly
{
    /// <param name="network">A stand-in for the network, for tests. Null in the product: the assembly then takes the one real network client.</param>
    IFleetWriter CreateWriter(
        TokenCredential credential, WritePermit permit, IRequestLedger ledger, IReleaseStore releases, TimeProvider time, HttpMessageHandler? network = null);

    /// <param name="network">A stand-in for the network, for tests. Null in the product.</param>
    IHostActions CreateHostActions(
        TokenCredential credential, WritePermit permit, IRequestLedger ledger, TimeProvider time, HttpMessageHandler? network = null);
}
