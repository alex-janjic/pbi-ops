using Azure.Core;
using PbiOps.Core.Changes;
using PbiOps.Core.Hosting;
using PbiOps.Core.Requests;
using PbiOps.PowerBi;
using PbiOps.PowerBi.Http;

namespace PbiOps.Writes;

/// <summary>
/// The one public way to a writer. One class in the server comes through here,
/// with a permit that says what the connection may change.
///
/// What comes out of here can change Power BI, within the permit it is given
/// and nothing else: every request still passes the receipt and the guard, and
/// the guard checks it against the scope made from that permit.
/// </summary>
public sealed class WriteAssembly : IWriteAssembly
{
    public IFleetWriter CreateWriter(
        TokenCredential credential, WritePermit permit, IRequestLedger ledger, IReleaseStore releases, TimeProvider time, HttpMessageHandler? network = null) =>
        new PowerBiFleetWriter(credential, ScopeOf(permit), network ?? MicrosoftHttp.CreateNetwork(), ledger, releases, time);

    public IHostActions CreateHostActions(
        TokenCredential credential, WritePermit permit, IRequestLedger ledger, TimeProvider time, HttpMessageHandler? network = null) =>
        new PowerBiHostActions(credential, ScopeOf(permit), network ?? MicrosoftHttp.CreateNetwork(), ledger, time);

    private static WriteScope ScopeOf(WritePermit permit) => new(permit.CapacityIds, permit.WorkspaceIds, permit.GatewayIds)
    {
        OnlyOwnWorkspaces = permit.OnlyOwnWorkspaces,
        WorkspaceCreated = permit.WorkspaceCreated,
        WorkspaceDeleted = permit.WorkspaceDeleted,
    };
}
