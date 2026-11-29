using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;

namespace PbiOps.Simulator;

/// <summary>
/// The demo fleet with the changes plans have made to it. The demo fleet is
/// the same every time; the changes are a journal replayed on top of it, so
/// what a plan did in the simulator is there on the next import.
/// </summary>
internal sealed class SimulatedEstate
{
    internal sealed class SimWorkspace(Guid id, Guid capacityId, string name)
    {
        public Guid Id { get; } = id;

        public Guid CapacityId { get; } = capacityId;

        public string Name { get; } = name;

        public List<ReportInfo> Reports { get; } = [];

        public List<SemanticModelInfo> Models { get; } = [];

        public List<WorkspaceAccessInfo> Access { get; } = [];

        public WorkspaceInfo ToInfo() => new(Id, CapacityId, Name, "Active", [.. Reports], [.. Models], [.. Access]);
    }

    private readonly List<SimWorkspace> _workspaces = [];
    private readonly Dictionary<Guid, SimWorkspace> _byId = [];
    private readonly List<DataConnectionInfo> _connections = [];
    private readonly Dictionary<Guid, ModelDatasourceInfo> _sources = [];
    private readonly Dictionary<Guid, RefreshInfo> _refresh = [];

    public IReadOnlyList<SimWorkspace> Workspaces => _workspaces;

    public IReadOnlyList<DataConnectionInfo> Connections => _connections;

    public IEnumerable<ModelDatasourceInfo> Sources(IReadOnlySet<Guid> workspaceIds) =>
        _workspaces.Where(x => workspaceIds.Contains(x.Id)).SelectMany(x => x.Models)
            .Select(x => _sources.GetValueOrDefault(x.Id)).Where(x => x is not null)!;

    public IEnumerable<RefreshInfo> Refreshes(IReadOnlySet<Guid> capacityIds) =>
        _workspaces.Where(x => capacityIds.Contains(x.CapacityId)).SelectMany(x => x.Models)
            .Select(x => _refresh.GetValueOrDefault(x.Id)).Where(x => x is not null)!;

    public static SimulatedEstate Build(IReadOnlyList<AppliedOperation> journal)
    {
        var estate = new SimulatedEstate();

        foreach (var capacityId in new[] { DemoFleet.Production.Id, DemoFleet.Uat.Id })
        {
            foreach (var info in DemoFleet.Workspaces(capacityId))
            {
                var workspace = new SimWorkspace(info.Id, info.CapacityId, info.Name);
                workspace.Reports.AddRange(info.Reports);
                workspace.Models.AddRange(info.SemanticModels);
                workspace.Access.AddRange(info.Access);
                estate.Add(workspace);
            }

            estate._connections.AddRange(DemoFleet.Connections(capacityId));
            foreach (var source in DemoFleet.ModelDatasources(capacityId)) estate._sources[source.SemanticModelId] = source;
            foreach (var refresh in DemoFleet.RefreshStates(capacityId)) estate._refresh[refresh.SemanticModelId] = refresh;
        }

        // What was done once is done: replaying must never fail, whatever the estate looks like by now.
        foreach (var applied in journal)
        {
            try
            {
                estate.Apply(applied.Operation, applied.At);
            }
            catch (ChangeFailedException)
            {
            }
        }

        return estate;
    }

    private void Add(SimWorkspace workspace)
    {
        _workspaces.Add(workspace);
        _byId[workspace.Id] = workspace;
    }

    private SimWorkspace Workspace(ItemRef reference, string name) =>
        _byId.GetValueOrDefault(reference.Value) ?? throw new ChangeFailedException($"Workspace {name} does not exist.");

    /// <summary>Makes one change. Returns the ID of what it created or made sure exists, when it does that.</summary>
    public Guid? Apply(FleetOperation operation, DateTimeOffset at)
    {
        switch (operation)
        {
            case CreateWorkspace create:
            {
                var existing = _workspaces.FirstOrDefault(x => string.Equals(x.Name, create.WorkspaceName, StringComparison.OrdinalIgnoreCase));
                if (existing is not null) return existing.Id;
                if (DemoFleet.Capacities.All(x => x.Id != create.CapacityId))
                {
                    throw new ChangeFailedException($"Capacity {create.CapacityName} does not exist.");
                }

                var workspace = new SimWorkspace(DemoFleet.CreatedId($"workspace:{create.WorkspaceName.ToLowerInvariant()}"), create.CapacityId, create.WorkspaceName);
                Add(workspace);
                return workspace.Id;
            }

            case DeleteWorkspace delete:
                if (delete.Workspace.Id is { } id && _byId.Remove(id, out var gone))
                {
                    _workspaces.Remove(gone);
                    foreach (var model in gone.Models)
                    {
                        _sources.Remove(model.Id);
                        _refresh.Remove(model.Id);
                    }
                }

                return null;

            case GrantAccess grant:
            {
                var workspace = Workspace(grant.Workspace, grant.WorkspaceName);
                workspace.Access.RemoveAll(x => x.PrincipalId == grant.PrincipalId);
                workspace.Access.Add(new WorkspaceAccessInfo(grant.PrincipalId, grant.DisplayName, grant.Kind, grant.Role,
                    Guid.TryParse(grant.PrincipalId, out var graphId) ? graphId : null));
                return null;
            }

            case RevokeAccess revoke:
                Workspace(revoke.Workspace, revoke.WorkspaceName).Access.RemoveAll(x => x.PrincipalId == revoke.PrincipalId);
                return null;

            case CreateConnection create:
            {
                var existing = _connections.FirstOrDefault(x => string.Equals(x.Name, create.ConnectionName, StringComparison.OrdinalIgnoreCase));
                if (existing is not null) return existing.Id;
                if (string.IsNullOrWhiteSpace(create.Path))
                {
                    throw new ChangeFailedException($"Connection {create.ConnectionName} has nowhere to point. Say where when applying the plan.");
                }

                if (ConnectionTemplates.Blanks(create.Path) is { Count: > 0 } blanks)
                {
                    throw new ChangeFailedException($"Where connection {create.ConnectionName} points still has a blank: {string.Join(", ", blanks)}.");
                }

                var connection = new DataConnectionInfo(
                    DemoFleet.CreatedId($"connection:{create.ConnectionName.ToLowerInvariant()}"), create.GatewayId, create.ConnectionName,
                    create.Type, create.Path, create.CredentialType ?? "Basic", "OnPremisesGateway");
                _connections.Add(connection);
                return connection.Id;
            }

            case DeleteConnection delete:
                _connections.RemoveAll(x => x.Id == delete.ConnectionId);
                return null;

            case PublishItem publish:
                return Publish(Workspace(publish.Workspace, publish.WorkspaceName), publish, at);

            case DeleteItem delete:
                if (_byId.GetValueOrDefault(delete.WorkspaceId) is { } from)
                {
                    from.Reports.RemoveAll(x => x.Id == delete.ItemId);
                    if (from.Models.RemoveAll(x => x.Id == delete.ItemId) > 0)
                    {
                        _sources.Remove(delete.ItemId);
                        _refresh.Remove(delete.ItemId);
                    }
                }

                return null;

            case BindToConnection bind:
                Bind(Workspace(bind.Workspace, bind.WorkspaceName), bind);
                return null;

            case RefreshModel refresh:
            {
                var model = Model(refresh.WorkspaceId, refresh.WorkspaceName, refresh.ModelId, refresh.ModelName);
                _refresh[model.Id] = new RefreshInfo(model.Id, "Completed", at, at.AddMinutes(1), _refresh.GetValueOrDefault(model.Id)?.ScheduleEnabled ?? true);
                return null;
            }

            case EnableRefreshSchedule enable:
            {
                var model = Model(enable.WorkspaceId, enable.WorkspaceName, enable.ModelId, enable.ModelName);
                var current = _refresh.GetValueOrDefault(model.Id);
                _refresh[model.Id] = new RefreshInfo(model.Id, current?.LastStatus, current?.LastStartedAt, current?.LastEndedAt, true);
                return null;
            }

            default:
                throw new ChangeFailedException($"The simulator does not know how to {operation.Action}.");
        }
    }

    private SemanticModelInfo Model(Guid workspaceId, string workspaceName, Guid modelId, string modelName) =>
        _byId.GetValueOrDefault(workspaceId)?.Models.FirstOrDefault(x => x.Id == modelId)
        ?? throw new ChangeFailedException($"Semantic model {modelName} is not in {workspaceName}.");

    private static Guid Publish(SimWorkspace workspace, PublishItem publish, DateTimeOffset at)
    {
        if (publish.Kind == CatalogKind.SemanticModel)
        {
            throw new ChangeFailedException("A semantic model is published with its report, not on its own.");
        }

        Guid? modelId = null;
        if (publish.Kind == CatalogKind.PowerBiReport)
        {
            // An interactive report arrives with the semantic model it is built on, under the same name.
            var model = workspace.Models.FirstOrDefault(x => x.Name == publish.ItemName);
            if (model is null)
            {
                model = new SemanticModelInfo(DemoFleet.CreatedId($"{workspace.Id}:model:{publish.ItemName}"), publish.ItemName, true, at);
                workspace.Models.Add(model);
            }

            modelId = model.Id;
        }

        var kind = publish.Kind == CatalogKind.PaginatedReport ? ReportKind.Paginated : ReportKind.PowerBi;
        var index = workspace.Reports.FindIndex(x => x.Name == publish.ItemName && x.Kind == kind);
        var report = new ReportInfo(
            index >= 0 ? workspace.Reports[index].Id : DemoFleet.CreatedId($"{workspace.Id}:report:{kind}:{publish.ItemName}"),
            publish.ItemName, kind, modelId, at);

        if (index >= 0) workspace.Reports[index] = report;
        else workspace.Reports.Add(report);
        return report.Id;
    }

    private void Bind(SimWorkspace workspace, BindToConnection bind)
    {
        var connection = _connections.FirstOrDefault(x => x.Id == bind.Connection.Value)
            ?? throw new ChangeFailedException($"Connection {bind.ConnectionName} does not exist.");

        if (bind.Kind != CatalogKind.SemanticModel)
        {
            // A paginated report's connection cannot be read back, here as in Power BI; it only has to be there.
            if (!workspace.Reports.Any(x => bind.ItemId is { } id ? x.Id == id : x.Name == bind.ItemName && x.Kind == ReportKind.Paginated))
            {
                throw new ChangeFailedException($"Report {bind.ItemName} is not in {workspace.Name}.");
            }

            return;
        }

        var model = workspace.Models.FirstOrDefault(x => bind.ItemId is { } id ? x.Id == id : x.Name == bind.ItemName)
            ?? throw new ChangeFailedException($"Semantic model {bind.ItemName} is not in {workspace.Name}.");

        var (server, database) = Target(connection.Path);
        _sources[model.Id] = new ModelDatasourceInfo(model.Id, connection.Id, connection.GatewayId, connection.Type, server, database);
    }

    /// <summary>The server and database a connection points at, from "server;database" or a connection string.</summary>
    private static (string? Server, string? Database) Target(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return (null, null);
        var parts = path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var named = parts.Where(x => x.Contains('=')).ToDictionary(x => x[..x.IndexOf('=')].ToLowerInvariant(), x => x[(x.IndexOf('=') + 1)..]);
        if (named.Count > 0) return (named.GetValueOrDefault("server") ?? named.GetValueOrDefault("host"), named.GetValueOrDefault("database"));
        return (parts.ElementAtOrDefault(0), parts.ElementAtOrDefault(1));
    }
}
