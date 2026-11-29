namespace PbiOps.Core.Fleet;

/*
 * What a fleet reader hands back. These are plain facts as the source reports
 * them: no customers, no health, no judgement. PBI-Ops works those out later
 * from what it imported.
 */

/// <summary>What the signed-in identity may do with a capacity, as the source reports it.</summary>
public enum CapacityRight
{
    /// <summary>It can see the capacity and do nothing with it.</summary>
    None,

    /// <summary>It can put workspaces on the capacity.</summary>
    Assign,

    /// <summary>It administers the capacity.</summary>
    Admin,
}

/// <param name="WorkspaceCount">How many workspaces sit on the capacity, when the source can say.</param>
/// <param name="Right">What the identity that asked may do with the capacity. Null when the source did not say.</param>
public sealed record CapacityInfo(Guid Id, string Name, string Sku, string Region, string State, int? WorkspaceCount, CapacityRight? Right = null);

public enum ReportKind
{
    /// <summary>An interactive Power BI report on a semantic model.</summary>
    PowerBi,

    /// <summary>A paginated (RDL) report.</summary>
    Paginated,
}

/// <param name="SemanticModelId">The model an interactive report is built on. Null for paginated reports.</param>
public sealed record ReportInfo(Guid Id, string Name, ReportKind Kind, Guid? SemanticModelId, DateTimeOffset? ModifiedAt);

public sealed record SemanticModelInfo(Guid Id, string Name, bool IsRefreshable, DateTimeOffset? CreatedAt);

public enum PrincipalKind
{
    User,
    Group,
    App,
}

/// <param name="Role">The workspace role as the source names it: Admin, Member, Contributor or Viewer.</param>
/// <param name="GraphId">The person's or group's ID in Microsoft Entra, when the source gives it. A person's subscriptions are read by it.</param>
public sealed record WorkspaceAccessInfo(string PrincipalId, string DisplayName, PrincipalKind Kind, string Role, Guid? GraphId = null);

/// <param name="AccessKnown">
/// False when the source did not say who has access, which is not the same as saying nobody has.
/// What was stored before is then kept, and never taken for a workspace everyone has left.
/// </param>
public sealed record WorkspaceInfo(
    Guid Id,
    Guid CapacityId,
    string Name,
    string State,
    IReadOnlyList<ReportInfo> Reports,
    IReadOnlyList<SemanticModelInfo> SemanticModels,
    IReadOnlyList<WorkspaceAccessInfo> Access,
    bool AccessKnown = true);

/// <summary>What the source's metadata scan says about a set of workspaces.</summary>
/// <param name="Datasources">Which data sources the semantic models in them use.</param>
/// <param name="Access">Who has access to each workspace, for the workspaces the scan said it for. One that is missing here was not spoken of.</param>
public sealed record EstateScan(
    IReadOnlyList<ModelDatasourceInfo> Datasources, IReadOnlyDictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>> Access)
{
    public static EstateScan Empty { get; } = new([], new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>>());
}

public sealed record GatewayInfo(Guid Id, string Name, string Type);

/// <summary>A connection (data source) as Power BI lists it. It never carries a secret, only the kind of credential.</summary>
/// <param name="Path">Where it points, as the source describes it, for example server and database.</param>
public sealed record DataConnectionInfo(
    Guid Id, Guid? GatewayId, string Name, string Type, string? Path, string? CredentialType, string? ConnectivityType);

/// <summary>Which data source a semantic model uses.</summary>
public sealed record ModelDatasourceInfo(Guid SemanticModelId, Guid DatasourceId, Guid? GatewayId, string Type, string? Server, string? Database);

/// <summary>The last refresh of a semantic model and whether its schedule is on.</summary>
public sealed record RefreshInfo(Guid SemanticModelId, string? LastStatus, DateTimeOffset? LastStartedAt, DateTimeOffset? LastEndedAt, bool? ScheduleEnabled);

/// <summary>
/// An email subscription someone set up in Power BI, as Power BI lists it for the person who owns it. Power BI sends it
/// as that person, so it is read per person; who receives it is not part of this.
/// </summary>
/// <param name="ArtifactId">What it sends: a report, or something PBI-Ops does not import, such as a dashboard.</param>
/// <param name="Frequency">How often, as Power BI says it, for example "Daily" or "Monthly".</param>
/// <param name="AttachmentFormat">The file it attaches, for example "PDF". Null or empty when it sends a link only.</param>
/// <param name="EndsAt">When Power BI stops sending it.</param>
public sealed record SubscriptionInfo(
    Guid Id, Guid OwnerId, Guid ArtifactId, string Title, bool Enabled, string? Frequency, string? AttachmentFormat,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);
