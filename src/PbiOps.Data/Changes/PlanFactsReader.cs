using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;

namespace PbiOps.Data.Changes;

/// <summary>
/// Reads what the planners look at from the imported estate. A plan is written
/// from the last import alone; nothing here calls Power BI.
/// </summary>
public sealed class PlanFactsReader(FleetDbContext db, CatalogReader catalog, ConnectionUsageReader usage, FindingsReader findings)
{
    public async Task<PlanningFacts> ReadAsync(Connection connection, CancellationToken cancellationToken)
    {
        var customers = await db.Customers.AsNoTracking().Where(x => x.ConnectionId == connection.Id)
            .Select(x => new PlanCustomer(x.Id, x.Key, x.DisplayName)).ToListAsync(cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null)
            .Select(x => new PlanWorkspace(x.Id, x.Name, x.CapacityId, x.CustomerId, x.Environment)).ToListAsync(cancellationToken);
        var known = workspaces.Select(x => x.Id).ToHashSet();

        var reports = await db.Reports.AsNoTracking().Where(x => x.RemovedAt == null)
            .Select(x => new { x.Id, x.WorkspaceId, x.Name, x.Kind }).ToListAsync(cancellationToken);
        var models = await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null)
            .Select(x => new { x.Id, x.WorkspaceId, x.Name }).ToListAsync(cancellationToken);
        List<PlanItem> items =
        [
            .. reports.Where(x => known.Contains(x.WorkspaceId)).Select(x => new PlanItem(
                x.Id, x.WorkspaceId, x.Name, x.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport)),
            .. models.Where(x => known.Contains(x.WorkspaceId)).Select(x => new PlanItem(x.Id, x.WorkspaceId, x.Name, CatalogKind.SemanticModel)),
        ];

        var modelIds = models.Select(x => x.Id).ToHashSet();
        var sources = (await db.ModelDatasources.AsNoTracking().Select(x => new PlanModelSource(x.SemanticModelId, x.DatasourceId)).ToListAsync(cancellationToken))
            .Where(x => modelIds.Contains(x.ModelId)).ToList();

        var gateways = await db.Gateways.AsNoTracking().Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null)
            .Select(x => new PlanGateway(x.Id, x.Name)).ToListAsync(cancellationToken);
        // A gateway chosen by hand is in scope from the moment it is chosen, before any import has seen it.
        gateways.AddRange(connection.Gateways.Where(x => gateways.All(g => g.Id != x.GatewayId)).Select(x => new PlanGateway(x.GatewayId, x.Name)));

        var matched = await usage.ReadAsync(cancellationToken);
        var access = (await db.WorkspaceAccess.AsNoTracking().ToListAsync(cancellationToken))
            .Where(x => known.Contains(x.WorkspaceId))
            .GroupBy(x => x.WorkspaceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Grant>)[.. g.Select(a => new Grant(a.PrincipalId, a.DisplayName, a.Kind, a.Role))]);
        var everyWorkspace = workspaces.ToDictionary(x => x.Id, x => access.GetValueOrDefault(x.Id, []));

        var standard = await catalog.ReadAsync(cancellationToken);

        // The newest release of each item is the one a plan publishes.
        var releases = (await db.Releases.AsNoTracking().Where(x => x.ConnectionId == connection.Id).ToListAsync(cancellationToken))
            .GroupBy(x => new CatalogKey(x.Name, x.Kind))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UploadedAt).ThenByDescending(x => x.Id).Select(x => new PlanRelease(x.Id, g.Key, x.Version)).First());
        var snapshot = await findings.ReadAsync(cancellationToken);
        var publications = await PublicationsAsync(connection.Id, cancellationToken);

        return new PlanningFacts(
            customers,
            connection.NamingRule,
            [.. connection.Scope.OrderBy(x => x.Name).Select(x => new PlanCapacity(x.CapacityId, x.Name))],
            gateways,
            workspaces,
            items,
            [.. matched.Connections.Select(x => new PlanConnection(
                x.Connection.Id, x.Connection.Name, x.Connection.Type, x.Connection.GatewayId, x.Connection.Path, x.Connection.CredentialType,
                x.CustomerIds, x.NamePattern))],
            sources,
            everyWorkspace,
            [.. AccessBaseline.Find(everyWorkspace).Usual.Select(x => x.Grant)],
            [.. standard.Catalog.Standard],
            releases,
            [.. snapshot.Open],
            connection.BindingRule,
            // A template on a gateway that has since left the scope makes no connection, so it is not offered.
            [.. connection.Templates.Where(x => gateways.Any(g => g.Id == x.GatewayId)).Select(x => new ConnectionTemplate(
                x.NamePattern, x.Type, x.GatewayId, "Basic", x.PathTemplate, 0, 0, x.PrivacyLevel, Declared: true))],
            standard.Expected.Packs,
            publications,
            connection.EnvironmentOrder);
    }

    /// <summary>
    /// Every release a plan published, oldest first, read from the plans' own steps. A step that publishes into a
    /// workspace an earlier step of the same plan created names that workspace by what the earlier step made.
    /// </summary>
    public async Task<IReadOnlyList<Publication>> PublicationsAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var plans = await db.ChangePlans.AsNoTracking().Where(x => x.ConnectionId == connectionId && x.Status != PlanStatus.Draft)
            .Select(x => new { x.Id, x.Kind }).ToDictionaryAsync(x => x.Id, x => x.Kind, cancellationToken);
        var ids = plans.Keys.ToList();
        var done = await db.ChangeSteps.AsNoTracking().Where(x => ids.Contains(x.PlanId) && x.Status == ChangeStepStatus.Done).ToListAsync(cancellationToken);
        var created = done.Where(x => x.ResultId is not null).ToDictionary(x => (x.PlanId, x.Ordinal), x => x.ResultId!.Value);

        return [.. done
            .Select(step => (Step: step, Publish: step.Operation as PublishItem))
            .Where(x => x.Publish is not null && x.Step.FinishedAt is not null)
            .Select(x => (x.Step, Publish: x.Publish!, WorkspaceId: x.Publish!.Workspace.Id
                ?? (x.Publish.Workspace.Step is { } ordinal && created.TryGetValue((x.Step.PlanId, ordinal), out var made) ? made : (Guid?)null)))
            .Where(x => x.WorkspaceId is not null)
            .Select(x => new Publication(
                x.Step.PlanId, plans[x.Step.PlanId], x.Step.Ordinal, x.WorkspaceId!.Value, new CatalogKey(x.Publish.ItemName, x.Publish.Kind),
                x.Publish.ReleaseId, x.Publish.Version, x.Publish.Replaces, x.Step.FinishedAt!.Value))
            .OrderBy(x => x.At).ThenBy(x => x.Ordinal)];
    }
}
