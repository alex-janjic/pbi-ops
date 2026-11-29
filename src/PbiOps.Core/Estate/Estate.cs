using PbiOps.Core.Fleet;

namespace PbiOps.Core.Estate;

/*
 * What PBI-Ops imported from Power BI. Rows are keyed by Microsoft's own
 * IDs, so importing again updates them instead of adding copies.
 *
 * An item that is no longer there is kept and marked removed, never deleted:
 * "it was here on Tuesday and gone on Wednesday" is worth knowing. It is only
 * marked removed by a read that finished for its capacity, so a failed or
 * partial import can never make things look deleted.
 */

public sealed class Workspace
{
    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public Guid CapacityId { get; private set; }

    public string Name { get; private set; } = "";

    public string State { get; private set; } = "";

    public Guid FirstSeenRunId { get; private set; }

    public Guid LastSeenRunId { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>The customer this workspace belongs to, once the naming rule is confirmed. Null when the name does not follow it.</summary>
    public Guid? CustomerId { get; private set; }

    /// <summary>For example "PROD", when the name says so.</summary>
    public string? Environment { get; private set; }

    public void AssignTo(Guid? customerId, string? environment)
    {
        CustomerId = customerId;
        Environment = environment;
    }

    private Workspace() { }

    public static Workspace Create(Guid connectionId, WorkspaceInfo info, Guid runId) =>
        new Workspace { Id = info.Id, ConnectionId = connectionId, FirstSeenRunId = runId }.Seen(info, runId);

    public Workspace Seen(WorkspaceInfo info, Guid runId)
    {
        CapacityId = info.CapacityId;
        Name = info.Name;
        State = info.State;
        LastSeenRunId = runId;
        RemovedAt = null;
        return this;
    }
}

public sealed class Report
{
    public Guid Id { get; private set; }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = "";

    public ReportKind Kind { get; private set; }

    public Guid? SemanticModelId { get; private set; }

    public DateTimeOffset? ModifiedAt { get; private set; }

    public Guid LastSeenRunId { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    private Report() { }

    public static Report Create(Guid workspaceId, ReportInfo info, Guid runId) =>
        new Report { Id = info.Id, WorkspaceId = workspaceId }.Seen(info, runId);

    public Report Seen(ReportInfo info, Guid runId)
    {
        Name = info.Name;
        Kind = info.Kind;
        SemanticModelId = info.SemanticModelId;
        ModifiedAt = info.ModifiedAt;
        LastSeenRunId = runId;
        RemovedAt = null;
        return this;
    }
}

public sealed class SemanticModel
{
    public Guid Id { get; private set; }

    public Guid WorkspaceId { get; private set; }

    public string Name { get; private set; } = "";

    /// <summary>
    /// The flag as Power BI reports it, kept as imported. Nothing is judged by it: on real tenants it does
    /// not agree with the refresh records, which are what say whether a model refreshes.
    /// </summary>
    public bool IsRefreshable { get; private set; }

    public DateTimeOffset? CreatedAt { get; private set; }

    public Guid LastSeenRunId { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>The last refresh, as Power BI reports it. Null when the model has no refresh on record.</summary>
    public string? LastRefreshStatus { get; private set; }

    public DateTimeOffset? LastRefreshStartedAt { get; private set; }

    public DateTimeOffset? LastRefreshEndedAt { get; private set; }

    /// <summary>Whether a refresh schedule is switched on. Null when unknown.</summary>
    public bool? RefreshScheduleEnabled { get; private set; }

    /// <summary>
    /// When the model last refreshed successfully, as far as PBI-Ops has seen. Power BI reports only the last refresh,
    /// so after a failure this is the success an earlier import saw. Null when none has been seen.
    /// </summary>
    public DateTimeOffset? LastSucceededAt { get; private set; }

    public void RecordRefresh(RefreshInfo? refresh)
    {
        LastRefreshStatus = refresh?.LastStatus;
        LastRefreshStartedAt = refresh?.LastStartedAt;
        LastRefreshEndedAt = refresh?.LastEndedAt;
        RefreshScheduleEnabled = refresh?.ScheduleEnabled;

        // A model with no refresh on record reads live or never refreshes: there is no success to keep.
        if (refresh is null) LastSucceededAt = null;
        else if (string.Equals(refresh.LastStatus, "Completed", StringComparison.OrdinalIgnoreCase)
            && (refresh.LastEndedAt ?? refresh.LastStartedAt) is { } done && (LastSucceededAt is null || done > LastSucceededAt))
        {
            LastSucceededAt = done;
        }
    }

    private SemanticModel() { }

    public static SemanticModel Create(Guid workspaceId, SemanticModelInfo info, Guid runId) =>
        new SemanticModel { Id = info.Id, WorkspaceId = workspaceId }.Seen(info, runId);

    public SemanticModel Seen(SemanticModelInfo info, Guid runId)
    {
        Name = info.Name;
        IsRefreshable = info.IsRefreshable;
        CreatedAt = info.CreatedAt;
        LastSeenRunId = runId;
        RemovedAt = null;
        return this;
    }
}

/// <summary>Who has access to a workspace right now. Unlike the items above this is replaced, not kept as history.</summary>
public sealed class WorkspaceAccess
{
    public Guid WorkspaceId { get; private set; }

    public string PrincipalId { get; private set; } = "";

    public string DisplayName { get; private set; } = "";

    public PrincipalKind Kind { get; private set; }

    public string Role { get; private set; } = "";

    /// <summary>The principal's ID in Microsoft Entra, when the source gave it. A person's subscriptions are read by it.</summary>
    public Guid? GraphId { get; private set; }

    private WorkspaceAccess() { }

    public static WorkspaceAccess Create(Guid workspaceId, WorkspaceAccessInfo info) =>
        new WorkspaceAccess { WorkspaceId = workspaceId, PrincipalId = info.PrincipalId }.Seen(info);

    public WorkspaceAccess Seen(WorkspaceAccessInfo info)
    {
        DisplayName = info.DisplayName;
        Kind = info.Kind;
        Role = info.Role;
        // A source that does not give the ID has not said it changed.
        GraphId = info.GraphId ?? GraphId;
        return this;
    }
}

public sealed class Gateway
{
    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public string Name { get; private set; } = "";

    public string Type { get; private set; } = "";

    public Guid LastSeenRunId { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    private Gateway() { }

    public static Gateway Create(Guid connectionId, GatewayInfo info, Guid runId) =>
        new Gateway { Id = info.Id, ConnectionId = connectionId }.Seen(info, runId);

    public Gateway Seen(GatewayInfo info, Guid runId)
    {
        Name = info.Name;
        Type = info.Type;
        LastSeenRunId = runId;
        RemovedAt = null;
        return this;
    }
}

/// <summary>A Power BI connection (data source). It never holds a secret: only where it points and the kind of credential.</summary>
public sealed class DataConnection
{
    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public Guid? GatewayId { get; private set; }

    public string Name { get; private set; } = "";

    public string Type { get; private set; } = "";

    public string? Path { get; private set; }

    public string? CredentialType { get; private set; }

    public string? ConnectivityType { get; private set; }

    public Guid LastSeenRunId { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    private DataConnection() { }

    public static DataConnection Create(Guid connectionId, DataConnectionInfo info, Guid runId) =>
        new DataConnection { Id = info.Id, ConnectionId = connectionId }.Seen(info, runId);

    public DataConnection Seen(DataConnectionInfo info, Guid runId)
    {
        GatewayId = info.GatewayId;
        Name = info.Name;
        Type = info.Type;
        Path = info.Path;
        CredentialType = info.CredentialType;
        ConnectivityType = info.ConnectivityType;
        LastSeenRunId = runId;
        RemovedAt = null;
        return this;
    }
}

/// <summary>Which data source a semantic model uses. Replaced on every import that reads lineage.</summary>
public sealed class ModelDatasource
{
    public Guid SemanticModelId { get; private set; }

    public Guid DatasourceId { get; private set; }

    public Guid? GatewayId { get; private set; }

    public string Type { get; private set; } = "";

    public string? Server { get; private set; }

    public string? Database { get; private set; }

    private ModelDatasource() { }

    public static ModelDatasource Create(ModelDatasourceInfo info) => new()
    {
        SemanticModelId = info.SemanticModelId,
        DatasourceId = info.DatasourceId,
        GatewayId = info.GatewayId,
        Type = info.Type,
        Server = info.Server,
        Database = info.Database,
    };
}
