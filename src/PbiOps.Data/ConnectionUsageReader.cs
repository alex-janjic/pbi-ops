using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;

namespace PbiOps.Data;

/// <param name="CustomerIds">The customers it serves. Several when their models share it; none when it could not be matched.</param>
/// <param name="MatchedBy">"lineage" when a semantic model uses it, "name" when only its name points at a customer, null when neither.</param>
/// <param name="NamePattern">What follows the workspace name in its name. Null when its name starts with no workspace's name.</param>
/// <param name="UsedByModels">Semantic models that read through it.</param>
public sealed record MatchedConnection(
    DataConnection Connection, IReadOnlyList<Guid> CustomerIds, string? MatchedBy, string? NamePattern, int UsedByModels);

/// <param name="Unseen">Data sources that models read from but that are not among the connections this sign-in can see.</param>
/// <param name="CustomersWithModelData">Customers with at least one model whose data source is known.</param>
public sealed record ConnectionUsage(
    IReadOnlyList<MatchedConnection> Connections,
    IReadOnlyList<UnseenDataSourceFact> Unseen,
    IReadOnlySet<Guid> CustomersWithModelData);

/// <summary>
/// Works out which customer each connection belongs to. Every screen that
/// shows that answer reads it from here, so they cannot disagree.
/// </summary>
public sealed class ConnectionUsageReader(FleetDbContext db)
{
    public async Task<ConnectionUsage> ReadAsync(CancellationToken cancellationToken)
    {
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null && x.CustomerId != null).ToListAsync(cancellationToken);
        var connections = await db.DataConnections.AsNoTracking().Where(x => x.RemovedAt == null).OrderBy(x => x.Name).ToListAsync(cancellationToken);

        // Which customers each data source serves, read from the models that use it.
        var usage = await db.ModelDatasources.AsNoTracking()
            .Join(db.SemanticModels.Where(m => m.RemovedAt == null), d => d.SemanticModelId, m => m.Id, (d, m) => new { d.DatasourceId, d.GatewayId, m.WorkspaceId })
            .ToListAsync(cancellationToken);
        var byId = workspaces.ToDictionary(x => x.Id);
        var byDatasource = usage.GroupBy(x => x.DatasourceId).ToDictionary(g => g.Key, g => (
            Models: g.Count(),
            GatewayId: g.Select(x => x.GatewayId).FirstOrDefault(x => x is not null),
            Customers: g.Select(x => byId.GetValueOrDefault(x.WorkspaceId)).Where(x => x is not null).Select(x => x!.CustomerId!.Value).Distinct().ToList()));

        // The longest workspace name first, so "Alder East" is tried before "Alder".
        var mains = workspaces.OrderByDescending(x => x.Name.Length).ToList();

        var matched = connections.Select(connection =>
        {
            var main = mains.FirstOrDefault(m => Core.Connections.ConnectionNaming.IsNamedAfter(connection.Name, m.Name));
            var pattern = main is null ? null : connection.Name[main.Name.Length..];

            if (byDatasource.TryGetValue(connection.Id, out var used) && used.Customers.Count > 0)
            {
                return new MatchedConnection(connection, used.Customers, "lineage", pattern, used.Models);
            }

            // A guess from the name, and labelled as one.
            return main is not null
                ? new MatchedConnection(connection, [main.CustomerId!.Value], "name", pattern, used.Models)
                : new MatchedConnection(connection, [], null, null, used.Models);
        }).ToList();

        var visible = connections.Select(x => x.Id).ToHashSet();
        var gateways = (await db.Gateways.AsNoTracking().Where(x => x.RemovedAt == null).Select(x => x.Id).ToListAsync(cancellationToken)).ToHashSet();

        return new ConnectionUsage(
            matched,
            [.. byDatasource.Where(x => !visible.Contains(x.Key)).Select(x => new UnseenDataSourceFact(
                x.Key, x.Value.GatewayId is { } gatewayId && !gateways.Contains(gatewayId) ? gatewayId : null, x.Value.Models, x.Value.Customers))],
            byDatasource.Values.SelectMany(x => x.Customers).ToHashSet());
    }
}
