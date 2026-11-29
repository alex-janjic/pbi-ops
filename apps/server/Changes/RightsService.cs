using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Access;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Changes;

/// <summary>
/// Gathers what a rights check needs and hands it to <see cref="RightsChecker"/>: who the connection signs
/// in as, its right on each capacity the plan uses, who is on each workspace the plan works in, and whether
/// Power BI hands over each gateway. Everything it sends is a read, and each one is on the receipt. It
/// stores nothing: the answer is worked out when it is asked for.
/// </summary>
internal sealed class RightsService(RealWrites real, IFleetReaderFactory readers, ILogger<RightsService> logger)
{
    private static readonly IReadOnlyDictionary<Guid, RightAnswer> NoGateways = new Dictionary<Guid, RightAnswer>();

    /// <summary>Call only for a connection whose estate may be changed: there is nothing to check where no plan can be applied.</summary>
    public async Task<(RightsIdentity Identity, IReadOnlyList<RightCheck> Checks)> CheckAsync(
        FleetDbContext db, Connection connection, IReadOnlyList<FleetOperation> operations, CancellationToken cancellationToken)
    {
        var gatewayIds = RightsChecker.GatewaysOf(operations);
        var gatewayNames = await db.Gateways.AsNoTracking().Where(x => x.ConnectionId == connection.Id && gatewayIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        // A gateway the owner put in scope by hand may never have been imported. It is named as the owner chose it.
        foreach (var chosen in connection.Gateways.Where(x => gatewayIds.Contains(x.GatewayId))) gatewayNames.TryAdd(chosen.GatewayId, chosen.Name);

        if (connection.Kind == ConnectionKind.Simulator)
        {
            var demo = new RightsIdentity(ConnectionKind.Simulator, null, null, null);
            return (demo, RightsChecker.Check(operations, new RightsFacts(demo, null, new Dictionary<Guid, IReadOnlyList<Grant>>(), NoGateways, gatewayNames, Demo: true)));
        }

        var identity = await real.IdentityAsync(connection, cancellationToken);

        var workspaceIds = RightsChecker.WorkspacesOf(operations);
        var access = (await db.WorkspaceAccess.AsNoTracking().Where(x => workspaceIds.Contains(x.WorkspaceId)).ToListAsync(cancellationToken))
            .GroupBy(x => x.WorkspaceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Grant>)[.. g.Select(x => new Grant(x.PrincipalId, x.DisplayName, x.Kind, x.Role))]);

        var facts = new RightsFacts(
            identity,
            RightsChecker.CapacitiesOf(operations).Count == 0 ? null : await CapacityRightsAsync(connection, cancellationToken),
            access,
            await real.GatewayRightsAsync(connection, gatewayIds, cancellationToken),
            gatewayNames);

        return (identity, RightsChecker.Check(operations, facts));
    }

    /// <summary>The identity's right on every capacity it can see, read live. Null when the capacities could not be read.</summary>
    private async Task<IReadOnlyDictionary<Guid, CapacityRight?>?> CapacityRightsAsync(Connection connection, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = readers.Create(connection);
            return (await reader.GetCapacitiesAsync(cancellationToken)).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Right);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not read the capacities while checking rights.");
            return null;
        }
    }
}
