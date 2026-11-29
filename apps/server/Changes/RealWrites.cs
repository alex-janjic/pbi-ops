using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Hosting;
using PbiOps.Core.Requests;
using PbiOps.Data;
using PbiOps.PowerBi;

namespace PbiOps.Server.Changes;

/// <summary>The most any connection of this server may do to a real estate, from Writes__Mode. A connection's own mode can only narrow it.</summary>
public enum WriteMode
{
    /// <summary>Nothing in a real Power BI estate can be changed from this server, whatever a connection says.</summary>
    Off,

    /// <summary>Only workspaces PBI-Ops itself created can be changed. Everything that was there before is refused.</summary>
    ManagedOnly,

    /// <summary>Each connection's owner decides. The default.</summary>
    On,
}

/// <summary>What the server was told about changing a real estate, from Writes__Mode.</summary>
internal sealed record WriteOptions(WriteMode Mode)
{
    public static WriteOptions Read(IConfiguration configuration)
    {
        var text = configuration["Writes:Mode"];
        if (string.IsNullOrWhiteSpace(text)) return new WriteOptions(WriteMode.On);

        // A value that is not understood must not be read as anything: someone who wrote it meant to limit this server,
        // and a guess could leave it wide open. By name only: a number would be read as a mode too.
        return Enum.GetValues<WriteMode>().Where(x => string.Equals(x.ToString(), text.Trim(), StringComparison.OrdinalIgnoreCase)).Cast<WriteMode?>().FirstOrDefault() is { } mode
            ? new WriteOptions(mode)
            : throw new InvalidOperationException($"Writes__Mode is \"{text}\". It must be On, ManagedOnly or Off.");
    }
}

/// <summary>For tests: a stand-in for the network that changes are sent to. Nothing in the product registers one.</summary>
internal sealed record WriteNetwork(Func<HttpMessageHandler> Create);

/// <summary>
/// Decides what may be changed in a real Power BI estate, and hands out the
/// only objects that can change it.
///
/// Two things decide: the mode the connection's owner chose, and Writes__Mode,
/// which whoever runs the server can use to hold every connection back. The
/// narrower of the two counts.
///
/// The answer is not a check made here and trusted. It is the scope handed to
/// the write assembly, whose guard refuses every request that names anything
/// outside it before it is sent. This is the one place in the server that
/// names that assembly.
/// </summary>
internal sealed class RealWrites(
    WriteOptions options, IServiceScopeFactory scopes, ConnectionCredentials credentials, IRequestLedger ledger, TimeProvider time,
    ILogger<RealWrites> logger, WriteNetwork? network = null)
{
    public const string OwnOnly = "Changes can be applied to workspaces PBI-Ops created. Everything that was there before is refused.";

    public const string ServerOff =
        "This server was started with Writes__Mode=Off. It only reads: no change is applied, and no embed token or export is asked for.";

    private const string NotOurs =
        "Embed tokens and exports are unlocked only for workspaces PBI-Ops created. This report is in one that was there before.";

    private const string NotInScope = "This report is in a workspace that is not in the capacities in scope.";

    private readonly IWriteAssembly _assembly = new PbiOps.Writes.WriteAssembly();

    /// <summary>The most any connection of this server may do.</summary>
    public WriteMode Ceiling => options.Mode;

    /// <summary>What may be done through this connection: what its owner chose, and never more than the server was started with.</summary>
    public ConnectionMode ModeFor(Connection connection) => options.Mode switch
    {
        WriteMode.Off => ConnectionMode.ReadOnly,
        WriteMode.ManagedOnly when connection.Mode == ConnectionMode.ReadWrite => ConnectionMode.ManagedOnly,
        _ => connection.Mode,
    };

    /// <param name="readOnlyReason">What to say when the connection's owner chose read-only.</param>
    public ChangeLock LockFor(Connection connection, string readOnlyReason) => ModeFor(connection) switch
    {
        ConnectionMode.ReadOnly => new ChangeLock(true, options.Mode == WriteMode.Off ? ServerOff : readOnlyReason),
        ConnectionMode.ManagedOnly => new ChangeLock(false, null, OwnOnly, Confirm: true),
        _ => new ChangeLock(false, null, Confirm: true),
    };

    /// <summary>Why these operations stay locked although the connection is open. Null when they do not.</summary>
    public async Task<string?> RefusalAsync(Connection connection, IReadOnlyList<FleetOperation> operations, CancellationToken cancellationToken)
    {
        var ownOnly = ModeFor(connection) == ConnectionMode.ManagedOnly;
        if (ownOnly && operations.Any(x => x.UsesGateway))
        {
            return "This plan creates, removes or uses connections on a gateway. That stays locked: changes are limited to workspaces PBI-Ops created.";
        }

        var allowed = await WorkspacesAsync(connection, cancellationToken);
        var outside = operations.Where(x => x.ExistingWorkspaces.Any(id => !allowed.Contains(id)))
            .Select(x => x.InWorkspace ?? "a workspace").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (outside.Count > 0)
        {
            var named = $"{string.Join(", ", outside.Take(3))}{(outside.Count > 3 ? $" and {outside.Count - 3:N0} more" : "")}";
            var count = outside.Count == 1 ? "a workspace" : $"{outside.Count:N0} workspaces";
            return ownOnly
                ? $"This plan acts in {count} PBI-Ops did not create: {named}. Changes are limited to workspaces PBI-Ops created."
                : $"This plan acts in {count} that {(outside.Count == 1 ? "is" : "are")} no longer in the capacities in scope: {named}. Import again, then write the plan again.";
        }

        var capacities = connection.Scope.Select(x => x.CapacityId).ToHashSet();
        if (operations.OfType<CreateWorkspace>().FirstOrDefault(x => !capacities.Contains(x.CapacityId)) is { } elsewhere)
        {
            return $"This plan creates a workspace on capacity {elsewhere.CapacityName}, which is not in scope.";
        }

        return null;
    }

    public async Task<ChangeLock> HostLockForAsync(Connection connection, Guid workspaceId, string readOnlyReason, CancellationToken cancellationToken)
    {
        var gate = LockFor(connection, readOnlyReason);
        if (gate.Locked || (await WorkspacesAsync(connection, cancellationToken)).Contains(workspaceId)) return gate;
        return new ChangeLock(true, ModeFor(connection) == ConnectionMode.ManagedOnly ? NotOurs : NotInScope);
    }

    /// <summary>A writer whose scope is what this connection may change. Call only when <see cref="LockFor"/> says it is open.</summary>
    public async Task<IFleetWriter> CreateWriterAsync(Connection connection, CancellationToken cancellationToken)
    {
        var ownOnly = ModeFor(connection) == ConnectionMode.ManagedOnly;
        var permit = new WritePermit(
            CapacityIds: [.. connection.Scope.Select(x => x.CapacityId)],
            WorkspaceIds: await WorkspacesAsync(connection, cancellationToken),
            // Limited to its own workspaces, PBI-Ops leaves every gateway alone: connections stay as they are.
            GatewayIds: ownOnly ? [] : await GatewaysAsync(connection, cancellationToken),
            OnlyOwnWorkspaces: ownOnly,
            WorkspaceCreated: (id, name, cancel) => RememberAsync(connection.Id, id, name, cancel),
            WorkspaceDeleted: (id, _) => ForgetAsync(connection.Id, id));

        return _assembly.CreateWriter(credentials.For(connection), permit, ledger.For(connection.Id), new Releases(scopes), time, network?.Create());
    }

    /// <summary>Host actions that can only be asked for reports in workspaces this connection may change.</summary>
    public async Task<IHostActions> CreateHostActionsAsync(Connection connection, CancellationToken cancellationToken)
    {
        var permit = new WritePermit([], await WorkspacesAsync(connection, cancellationToken), [], OnlyOwnWorkspaces: ModeFor(connection) == ConnectionMode.ManagedOnly);
        return _assembly.CreateHostActions(credentials.For(connection), permit, ledger.For(connection.Id), time, network?.Create());
    }

    /// <summary>
    /// Asks Power BI, for each of these gateways, whether the connection's identity administers it. It reads and changes
    /// nothing, and it goes out the same way a change would: through the guard, with the scope this connection has. So a
    /// gateway that could not be changed is answered by the guard and never asked about.
    /// Call only when <see cref="LockFor"/> says the connection is open.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, RightAnswer>> GatewayRightsAsync(
        Connection connection, IReadOnlyCollection<Guid> gatewayIds, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<Guid, RightAnswer>();
        if (gatewayIds.Count == 0) return answers;

        using var writer = await CreateWriterAsync(connection, cancellationToken);
        if (writer is not IRightsProbe probe) return answers;
        foreach (var id in gatewayIds.Distinct()) answers[id] = await probe.GatewayAdminAsync(id, cancellationToken);
        return answers;
    }

    /// <summary>
    /// Who the connection signs in as, read from the token it is issued. For telling the operator only:
    /// the values are compared with what was imported and nothing is allowed on the strength of them.
    /// </summary>
    public async Task<RightsIdentity> IdentityAsync(Connection connection, CancellationToken cancellationToken)
    {
        var claims = TokenClaims.None;
        try
        {
            var token = await credentials.For(connection).GetTokenAsync(new Azure.Core.TokenRequestContext([PowerBiFleetReader.PowerBiScope]), cancellationToken);
            claims = TokenClaims.Read(token.Token);
        }
        catch (Exception exception) when (exception is Azure.Identity.CredentialUnavailableException or Azure.Identity.AuthenticationFailedException)
        {
            logger.LogWarning("The connection could not sign in while its rights were being checked: {Reason}", exception.Message);
        }

        return new RightsIdentity(
            connection.Kind,
            connection.Kind == ConnectionKind.AzureCli ? claims.Account ?? connection.Account : null,
            claims.ObjectId,
            connection.ClientId?.ToString() ?? claims.ClientId);
    }

    /// <summary>The workspaces PBI-Ops itself created through this connection, as it keeps them on record.</summary>
    public async Task<HashSet<Guid>> ManagedAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        return [.. await db.ManagedWorkspaces.AsNoTracking().Where(x => x.ConnectionId == connectionId).Select(x => x.WorkspaceId).ToListAsync(cancellationToken)];
    }

    /// <summary>
    /// The workspaces this connection may change. Limited to its own: the ones on record as created by PBI-Ops.
    /// Otherwise those and every workspace imported from a capacity that is in scope now.
    /// </summary>
    private async Task<HashSet<Guid>> WorkspacesAsync(Connection connection, CancellationToken cancellationToken)
    {
        var allowed = await ManagedAsync(connection.Id, cancellationToken);
        if (ModeFor(connection) != ConnectionMode.ReadWrite) return allowed;

        var capacities = connection.Scope.Select(x => x.CapacityId).ToList();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        allowed.UnionWith(await db.Workspaces.AsNoTracking()
            .Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null && capacities.Contains(x.CapacityId)).Select(x => x.Id).ToListAsync(cancellationToken));
        return allowed;
    }

    /// <summary>
    /// The gateways the workspaces in scope use, and the ones the owner put in scope by hand: the only
    /// ones a connection can be created on or bound to.
    /// </summary>
    private async Task<List<Guid>> GatewaysAsync(Connection connection, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var used = await db.Gateways.AsNoTracking().Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null).Select(x => x.Id).ToListAsync(cancellationToken);
        return [.. used.Union(connection.Gateways.Select(x => x.GatewayId))];
    }

    private async Task RememberAsync(Guid connectionId, Guid workspaceId, string name, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        if (!await db.ManagedWorkspaces.AnyAsync(x => x.ConnectionId == connectionId && x.WorkspaceId == workspaceId, cancellationToken))
        {
            db.ManagedWorkspaces.Add(ManagedWorkspace.Create(connectionId, workspaceId, name, time.GetUtcNow()));
            // Not cancelled half-way: the workspace exists now, and it must be on record that it is ours.
            await db.SaveChangesAsync(CancellationToken.None);
        }

        logger.LogWarning("Workspace {Name} ({WorkspaceId}) was created in Power BI. It is on record as one PBI-Ops created.", name, workspaceId);
    }

    private async Task ForgetAsync(Guid connectionId, Guid workspaceId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        await db.ManagedWorkspaces.Where(x => x.ConnectionId == connectionId && x.WorkspaceId == workspaceId).ExecuteDeleteAsync(CancellationToken.None);
        logger.LogWarning("Workspace {WorkspaceId} was deleted in Power BI and is no longer on record.", workspaceId);
    }

    /// <summary>The files a writer publishes, read from the database each time one is needed. It can read; it can change nothing.</summary>
    private sealed class Releases(IServiceScopeFactory scopes) : IReleaseStore
    {
        public async Task<(Release Release, byte[] Content)?> ReadAsync(Guid releaseId, CancellationToken cancellationToken)
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IReleaseStore>().ReadAsync(releaseId, cancellationToken);
        }
    }
}
