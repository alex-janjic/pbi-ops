using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;

namespace PbiOps.Core.Changes;

/// <summary>
/// The thing a step acts on: one that exists already, by its ID, or the one an
/// earlier step of the same plan creates. A plan is written before anything
/// exists, so "the workspace step 1 creates" has to be sayable.
/// </summary>
public readonly record struct ItemRef(Guid? Id, int? Step)
{
    public static ItemRef Existing(Guid id) => new(id, null);

    public static ItemRef CreatedBy(int step) => new(null, step);

    /// <summary>The same reference with the ID filled in, once the step that creates the item has run.</summary>
    public ItemRef Resolve(Func<int, Guid> created) => Id is not null ? this : Existing(created(Step!.Value));

    /// <summary>The item when it exists already: empty for one an earlier step of the plan creates.</summary>
    [JsonIgnore]
    public IReadOnlyList<Guid> IfExisting => Id is { } id ? [id] : [];

    /// <summary>The ID. Only valid on a resolved reference.</summary>
    [JsonIgnore]
    public Guid Value => Id ?? throw new InvalidOperationException($"The item step {Step} creates does not exist yet.");
}

/// <summary>
/// One change to a Power BI estate. This is the whole vocabulary: a plan is a
/// list of these, a preview is their descriptions, and a writer is something
/// that can carry each one out.
///
/// Every operation must be safe to repeat. A plan that stopped half-way is
/// continued by running the interrupted step again, so "create" means "make
/// sure it exists" and "delete" means "make sure it is gone".
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(CreateWorkspace), CreateWorkspace.Name_)]
[JsonDerivedType(typeof(DeleteWorkspace), DeleteWorkspace.Name_)]
[JsonDerivedType(typeof(GrantAccess), GrantAccess.Name_)]
[JsonDerivedType(typeof(RevokeAccess), RevokeAccess.Name_)]
[JsonDerivedType(typeof(CreateConnection), CreateConnection.Name_)]
[JsonDerivedType(typeof(DeleteConnection), DeleteConnection.Name_)]
[JsonDerivedType(typeof(PublishItem), PublishItem.Name_)]
[JsonDerivedType(typeof(DeleteItem), DeleteItem.Name_)]
[JsonDerivedType(typeof(BindToConnection), BindToConnection.Name_)]
[JsonDerivedType(typeof(RefreshModel), RefreshModel.Name_)]
[JsonDerivedType(typeof(EnableRefreshSchedule), EnableRefreshSchedule.Name_)]
public abstract record FleetOperation
{
    /// <summary>What it does, as a stable code, for example "create-workspace".</summary>
    [JsonIgnore]
    public abstract string Action { get; }

    /// <summary>What kind of thing it acts on: "workspace", "access", "connection", "report" or "model".</summary>
    [JsonIgnore]
    public abstract string Target { get; }

    /// <summary>True when it removes something that cannot be brought back by running the plan again.</summary>
    [JsonIgnore]
    public virtual bool Destructive => false;

    /// <summary>
    /// The workspaces it acts in that exist already. A workspace an earlier step of the same plan creates
    /// is not among them. This is what decides whether a plan stays inside what may be changed.
    /// </summary>
    [JsonIgnore]
    public virtual IReadOnlyList<Guid> ExistingWorkspaces => [];

    /// <summary>The name of the workspace it acts in or creates. Null for an operation on a connection alone.</summary>
    [JsonIgnore]
    public virtual string? InWorkspace => null;

    /// <summary>True when it creates, deletes or uses a connection on a gateway.</summary>
    [JsonIgnore]
    public virtual bool UsesGateway => false;

    /// <summary>The change in a sentence, as shown in a preview.</summary>
    public abstract string Describe();

    /// <summary>The same operation with every "created by step N" reference replaced by the real ID.</summary>
    public virtual FleetOperation Resolve(Func<int, Guid> created) => this;

    protected static string Say(CatalogKind kind) => kind switch
    {
        CatalogKind.PaginatedReport => "paginated report",
        CatalogKind.PowerBiReport => "report",
        _ => "semantic model",
    };

    protected static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";
}

/// <summary>Makes sure a workspace of this name exists on the capacity.</summary>
public sealed record CreateWorkspace(string WorkspaceName, Guid CapacityId, string CapacityName) : FleetOperation
{
    internal const string Name_ = "create-workspace";

    public override string Action => Name_;

    public override string Target => "workspace";

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => $"Create workspace {WorkspaceName} on capacity {CapacityName}.";
}

/// <summary>Deletes a workspace and everything in it.</summary>
/// <param name="Reports">How many reports go with it, as of the last import.</param>
/// <param name="Models">How many semantic models go with it, as of the last import.</param>
public sealed record DeleteWorkspace(ItemRef Workspace, string WorkspaceName, int Reports, int Models) : FleetOperation
{
    internal const string Name_ = "delete-workspace";

    public override string Action => Name_;

    public override string Target => "workspace";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => Workspace.IfExisting;

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override bool Destructive => true;

    public override string Describe() => Reports + Models == 0
        ? $"Delete workspace {WorkspaceName}. It is empty."
        : $"Delete workspace {WorkspaceName} with its {Count(Reports, "report", "reports")} and {Count(Models, "semantic model", "semantic models")}.";

    public override FleetOperation Resolve(Func<int, Guid> created) => this with { Workspace = Workspace.Resolve(created) };
}

/// <summary>Makes sure a principal has this role on a workspace.</summary>
public sealed record GrantAccess(
    ItemRef Workspace, string WorkspaceName, string PrincipalId, string DisplayName, PrincipalKind Kind, string Role) : FleetOperation
{
    internal const string Name_ = "grant-access";

    public override string Action => Name_;

    public override string Target => "access";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => Workspace.IfExisting;

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => $"Give {DisplayName} ({Kind.ToString().ToLowerInvariant()}) the {Role} role on {WorkspaceName}.";

    public override FleetOperation Resolve(Func<int, Guid> created) => this with { Workspace = Workspace.Resolve(created) };
}

/// <summary>Makes sure a principal no longer has access to a workspace.</summary>
public sealed record RevokeAccess(ItemRef Workspace, string WorkspaceName, string PrincipalId, string DisplayName) : FleetOperation
{
    internal const string Name_ = "revoke-access";

    public override string Action => Name_;

    public override string Target => "access";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => Workspace.IfExisting;

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override bool Destructive => true;

    public override string Describe() => $"Remove {DisplayName} from {WorkspaceName}.";

    public override FleetOperation Resolve(Func<int, Guid> created) => this with { Workspace = Workspace.Resolve(created) };
}

/// <summary>
/// Makes sure a connection of this name exists on the gateway. A plan never holds the
/// credential: whoever applies the plan supplies it then, and it is used once and not stored.
/// </summary>
/// <param name="Path">Where it points. Null when it could not be worked out and must be given when applying.</param>
/// <param name="PrivacyLevel">The privacy level it is given. Null for Power BI's own default, None.</param>
public sealed record CreateConnection(
    string ConnectionName, string Type, Guid? GatewayId, string? GatewayName, string? Path, string? CredentialType,
    string? PrivacyLevel = null) : FleetOperation
{
    internal const string Name_ = "create-connection";

    public override string Action => Name_;

    public override string Target => "connection";

    [JsonIgnore]
    public override bool UsesGateway => true;

    public override string Describe() =>
        $"Create connection {ConnectionName} ({Type}){(GatewayName is null ? "" : $" on gateway {GatewayName}")}"
        + (Path is null ? ". Where it points is asked for when the plan is applied." : $", pointing at {Path}.")
        + " Its credential is asked for when the plan is applied and is not stored.";
}

/// <summary>Makes sure a connection is gone.</summary>
public sealed record DeleteConnection(Guid ConnectionId, Guid? GatewayId, string ConnectionName) : FleetOperation
{
    internal const string Name_ = "delete-connection";

    public override string Action => Name_;

    public override string Target => "connection";

    public override bool Destructive => true;

    [JsonIgnore]
    public override bool UsesGateway => true;

    public override string Describe() => $"Delete connection {ConnectionName}.";
}

/// <summary>
/// Publishes a release of a standard item into a workspace, replacing the copy that is there.
/// Publishing an interactive report brings the semantic model of the same name with it.
/// </summary>
/// <param name="Replaces">True when the workspace already has the item.</param>
public sealed record PublishItem(
    ItemRef Workspace, string WorkspaceName, string ItemName, CatalogKind Kind, Guid ReleaseId, string Version, bool Replaces) : FleetOperation
{
    internal const string Name_ = "publish-item";

    public override string Action => Name_;

    public override string Target => "report";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => Workspace.IfExisting;

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => Replaces
        ? $"Replace {Say(Kind)} {ItemName} in {WorkspaceName} with release {Version}."
        : $"Publish {Say(Kind)} {ItemName}, release {Version}, to {WorkspaceName}.";

    public override FleetOperation Resolve(Func<int, Guid> created) => this with { Workspace = Workspace.Resolve(created) };
}

/// <summary>Makes sure a report or semantic model is gone from a workspace.</summary>
public sealed record DeleteItem(Guid WorkspaceId, string WorkspaceName, Guid ItemId, string ItemName, CatalogKind Kind) : FleetOperation
{
    internal const string Name_ = "delete-item";

    public override string Action => Name_;

    public override string Target => Kind == CatalogKind.SemanticModel ? "model" : "report";

    public override bool Destructive => true;

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => [WorkspaceId];

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => $"Delete {Say(Kind)} {ItemName} from {WorkspaceName}.";
}

/// <summary>Points a semantic model or a paginated report at a connection, so it reads its data through it.</summary>
/// <param name="ItemId">The item's ID when it exists already. Null when an earlier step publishes it; it is then found by name.</param>
/// <param name="GatewayId">The gateway the connection sits on, which Power BI asks for when binding.</param>
public sealed record BindToConnection(
    ItemRef Workspace, string WorkspaceName, Guid? ItemId, string ItemName, CatalogKind Kind, ItemRef Connection, string ConnectionName,
    Guid? GatewayId = null) : FleetOperation
{
    internal const string Name_ = "bind-to-connection";

    public override string Action => Name_;

    public override string Target => Kind == CatalogKind.SemanticModel ? "model" : "report";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => Workspace.IfExisting;

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    [JsonIgnore]
    public override bool UsesGateway => true;

    public override string Describe() => $"Point {Say(Kind)} {ItemName} in {WorkspaceName} at connection {ConnectionName}.";

    public override FleetOperation Resolve(Func<int, Guid> created) =>
        this with { Workspace = Workspace.Resolve(created), Connection = Connection.Resolve(created) };
}

/// <summary>Starts a refresh of a semantic model.</summary>
public sealed record RefreshModel(Guid WorkspaceId, string WorkspaceName, Guid ModelId, string ModelName) : FleetOperation
{
    internal const string Name_ = "refresh-model";

    public override string Action => Name_;

    public override string Target => "model";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => [WorkspaceId];

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => $"Start a refresh of semantic model {ModelName} in {WorkspaceName}.";
}

/// <summary>Switches a semantic model's refresh schedule back on.</summary>
public sealed record EnableRefreshSchedule(Guid WorkspaceId, string WorkspaceName, Guid ModelId, string ModelName) : FleetOperation
{
    internal const string Name_ = "enable-refresh-schedule";

    public override string Action => Name_;

    public override string Target => "model";

    [JsonIgnore]
    public override IReadOnlyList<Guid> ExistingWorkspaces => [WorkspaceId];

    [JsonIgnore]
    public override string? InWorkspace => WorkspaceName;

    public override string Describe() => $"Switch the refresh schedule of semantic model {ModelName} in {WorkspaceName} back on.";
}

/// <summary>How operations are written down, in the database and in the simulator's journal.</summary>
public static class OperationJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        // Only what an operation is made of is written down. What it says about itself (its action, the
        // workspaces it acts in) is worked out from that each time, and never read back from storage.
        IgnoreReadOnlyProperties = true,
        // The database stores the document in its own key order, so "op" need not come first.
        AllowOutOfOrderMetadataProperties = true,
    };

    public static string Write(FleetOperation operation) => JsonSerializer.Serialize(operation, Options);

    public static FleetOperation Read(string json) =>
        JsonSerializer.Deserialize<FleetOperation>(json, Options) ?? throw new JsonException("An operation cannot be null.");
}
