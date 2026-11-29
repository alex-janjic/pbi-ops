using PbiOps.Core.Customers;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;

namespace PbiOps.Core.Connections;

public enum ConnectionKind
{
    /// <summary>A simulated fleet with invented customers. Nothing leaves the machine.</summary>
    Simulator,

    /// <summary>A real tenant, reached with the Azure CLI sign-in of whoever runs the server.</summary>
    AzureCli,

    /// <summary>A real tenant, reached as an application registered in Microsoft Entra ID, with a client secret. For servers and containers.</summary>
    ServicePrincipal,

    /// <summary>A real tenant, reached with the identity Azure gives the machine or pod the server runs on. No secret exists.</summary>
    ManagedIdentity,
}

/// <summary>What PBI-Ops may do through a connection. The owner chooses it, and can change it.</summary>
public enum ConnectionMode
{
    /// <summary>PBI-Ops reads and never changes anything. Plans can be written and read, not applied.</summary>
    ReadOnly,

    /// <summary>PBI-Ops may create workspaces and change those. Everything that was there before is refused.</summary>
    ManagedOnly,

    /// <summary>PBI-Ops may change what is in the capacities in scope, by applying a plan. What a new connection starts with.</summary>
    ReadWrite,
}

/// <summary>
/// A capacity the operator chose to read. Only chosen capacities are stored:
/// the others a connection can see are listed live and never written down.
/// </summary>
public sealed class ScopedCapacity
{
    public ScopedCapacity(Guid capacityId, string name, string sku, string region)
    {
        CapacityId = capacityId;
        Name = name;
        Sku = sku;
        Region = region;
    }

    public Guid CapacityId { get; private set; }

    public string Name { get; private set; }

    public string Sku { get; private set; }

    public string Region { get; private set; }

    internal void Refresh(CapacityInfo capacity)
    {
        Name = capacity.Name;
        Sku = capacity.Sku;
        Region = capacity.Region;
    }
}

/// <summary>How a connection's name is tied to the name of the workspace it serves.</summary>
public static class ConnectionNaming
{
    /// <summary>
    /// True when the connection's name is the workspace's name and then an ending, such as "-Warehouse" or
    /// " (reports)". The ending starts with whatever separator the estate uses; none is assumed.
    /// </summary>
    public static bool IsNamedAfter(string connection, string workspace) =>
        connection.Length > workspace.Length
        && connection.StartsWith(workspace, StringComparison.OrdinalIgnoreCase)
        && !char.IsLetterOrDigit(connection[workspace.Length]);
}

/// <summary>
/// Which of a customer's connections its items read through, where the operator has said so.
/// A connection is named by what follows the workspace name in its name, for example "-Warehouse".
/// </summary>
public sealed class BindingRule
{
    public const int MaximumPatternLength = 200;

    public BindingRule(string? modelPattern, string? paginatedPattern)
    {
        ModelPattern = string.IsNullOrWhiteSpace(modelPattern) ? null : modelPattern.Trim();
        PaginatedPattern = string.IsNullOrWhiteSpace(paginatedPattern) ? null : paginatedPattern.Trim();
    }

    /// <summary>The connection semantic models read through. Null to let PBI-Ops work it out from lineage.</summary>
    public string? ModelPattern { get; private set; }

    /// <summary>The connection paginated reports read through. Null to let PBI-Ops work it out, when it can.</summary>
    public string? PaginatedPattern { get; private set; }
}

/// <summary>
/// A gateway the owner put in scope by hand. A gateway that a semantic model in scope reads through
/// is in scope without this; one that nothing uses yet, as on a new estate, has to be chosen.
/// </summary>
public sealed class ScopedGateway
{
    public ScopedGateway(Guid gatewayId, string name, string type)
    {
        GatewayId = gatewayId;
        Name = name;
        Type = type;
    }

    public Guid GatewayId { get; private set; }

    public string Name { get; private set; }

    public string Type { get; private set; }
}

/// <summary>
/// How one kind of connection is made for every customer, as the operator wrote it down. Where the
/// fleet already has customers PBI-Ops learns this from their connections; a template says it where
/// there is nothing to learn from, or where what was learned is not what is wanted.
/// </summary>
public sealed class DeclaredTemplate
{
    public const int MaximumPatternLength = BindingRule.MaximumPatternLength;
    public const int MaximumPathLength = 1000;

    /// <summary>The kinds of connection PBI-Ops knows how to create, as Power BI names them.</summary>
    public static readonly IReadOnlyList<string> Types = ["PostgreSql", "Sql", "MySql", "Odbc"];

    /// <summary>The privacy levels Power BI knows. None is what Power BI itself uses when nothing is said.</summary>
    public static readonly IReadOnlyList<string> PrivacyLevels = ["None", "Organizational", "Private", "Public"];

    public DeclaredTemplate(string namePattern, string type, Guid gatewayId, string pathTemplate, string privacyLevel)
    {
        NamePattern = namePattern;
        Type = type;
        GatewayId = gatewayId;
        PathTemplate = pathTemplate;
        PrivacyLevel = privacyLevel;
    }

    /// <summary>What follows the workspace's name in the connection's name, for example "-Warehouse".</summary>
    public string NamePattern { get; private set; }

    public string Type { get; private set; }

    /// <summary>The gateway the connection is created on. It must be in scope.</summary>
    public Guid GatewayId { get; private set; }

    /// <summary>Where it points, with "{customer}", "{customer:lower}" or "{customer:upper}" where the customer's name goes.</summary>
    public string PathTemplate { get; private set; }

    public string PrivacyLevel { get; private set; }

    /// <summary>
    /// What is wrong with a path for this type, in a sentence. Null when it can be used. A blank such as
    /// "&lt;database&gt;" is allowed: it is filled in for each customer when the plan is written.
    /// </summary>
    public static string? PathProblem(string type, string? path)
    {
        var text = (path ?? "").Trim();
        if (text.Length == 0) return "Say where the connection points.";
        if (text.Length > MaximumPathLength) return $"Use at most {MaximumPathLength:N0} characters.";
        if (string.Equals(type, "Odbc", StringComparison.OrdinalIgnoreCase))
        {
            return text.Contains('=') ? null : "An ODBC connection points at a connection string, for example \"dsn=Reporting;database={customer:lower}\".";
        }

        var parts = text.Split(';', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts.All(x => x.Length > 0 && !x.Contains('='))
            ? null
            : "Give a server and a database, as \"server;database\", for example \"db.example.com;{customer:lower}\".";
    }
}

/// <summary>How this installation is connected to a Power BI estate. There is at most one.</summary>
public sealed class Connection
{
    private readonly List<CapabilityResult> _capabilities = [];
    private readonly List<ScopedCapacity> _scope = [];
    private readonly List<ScopedGateway> _gateways = [];
    private readonly List<DeclaredTemplate> _templates = [];

    public Guid Id { get; private set; }

    public ConnectionKind Kind { get; private set; }

    public string DisplayName { get; private set; } = "";

    /// <summary>What PBI-Ops may do through this connection. A connection made before changes existed stays read-only until an owner says otherwise.</summary>
    public ConnectionMode Mode { get; private set; } = ConnectionMode.ReadWrite;

    public void SetMode(ConnectionMode mode) => Mode = mode;

    /// <summary>
    /// Whether the import reads Power BI's activity log, for how often reports are opened. Only counts are kept.
    /// An owner can switch it off where reading the log is not wanted.
    /// </summary>
    public bool ReadsUsage { get; private set; } = true;

    public void ReadUsage(bool read) => ReadsUsage = read;

    /// <summary>How old, in hours, a customer's data may be: the promise freshness is measured against.</summary>
    public int FreshnessHours { get; private set; } = Freshness.FreshnessPromise.DefaultHours;

    public void PromiseFreshness(int hours) =>
        FreshnessHours = Freshness.FreshnessPromise.Problem(hours) is { } problem ? throw new ArgumentOutOfRangeException(nameof(hours), problem) : hours;

    /// <summary>Renames the tenant as people see it, for example after the customer or organisation it is.</summary>
    public void Rename(string displayName)
    {
        var name = displayName.Trim();
        if (name.Length is 0 or > 200) throw new ArgumentException("A tenant's name is from 1 to 200 characters.", nameof(displayName));
        DisplayName = name;
    }

    /// <summary>The Microsoft tenant, for a real connection.</summary>
    public Guid? TenantId { get; private set; }

    /// <summary>The signed-in account, for a real connection. Shown so the operator knows whose rights are used.</summary>
    public string? Account { get; private set; }

    /// <summary>The application (client) ID, for a service principal or a user-assigned managed identity.</summary>
    public Guid? ClientId { get; private set; }

    /// <summary>
    /// A service principal's client secret, encrypted by the server before it is stored. Null when the
    /// server reads the secret from its own configuration instead, or when the connection has none.
    /// </summary>
    public string? ProtectedSecret { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the capabilities were last checked.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    public IReadOnlyList<CapabilityResult> Capabilities => _capabilities;

    /// <summary>The capacities PBI-Ops may read through this connection. Empty until the operator chooses.</summary>
    public IReadOnlyList<ScopedCapacity> Scope => _scope;

    /// <summary>The scope in the form the guard checks every request against.</summary>
    public IReadScope ReadScope => new ReadScope(_scope.Select(x => x.CapacityId), []);

    /// <summary>How workspace names map to customers. Null until the operator has confirmed a rule.</summary>
    public NamingRule? NamingRule { get; private set; }

    public void ConfirmNamingRule(NamingRule rule) => NamingRule = rule;

    /// <summary>
    /// The environments in the order a release moves through them, first to last, as the operator stated it.
    /// Empty while the order is read off their names.
    /// </summary>
    public List<string> EnvironmentOrder { get; private set; } = [];

    public void SetEnvironmentOrder(IEnumerable<string> order) =>
        EnvironmentOrder = [.. order.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Which connections items read through, where the operator has ruled. Null while everything is worked out.</summary>
    public BindingRule? BindingRule { get; private set; }

    public void SetBindingRule(BindingRule rule) => BindingRule = rule.ModelPattern is null && rule.PaginatedPattern is null ? null : rule;

    /// <summary>Gateways the owner put in scope by hand, beside the ones the models in scope read through.</summary>
    public IReadOnlyList<ScopedGateway> Gateways => _gateways;

    /// <summary>Replaces the gateways chosen by hand with exactly these.</summary>
    public void SetGateways(IEnumerable<GatewayInfo> gateways)
    {
        _gateways.Clear();
        _gateways.AddRange(gateways.DistinctBy(x => x.Id).Select(x => new ScopedGateway(x.Id, x.Name, x.Type)));
    }

    /// <summary>How connections are made for a customer, where the operator wrote it down.</summary>
    public IReadOnlyList<DeclaredTemplate> Templates => _templates;

    /// <summary>Adds a template, or replaces the one with the same ending.</summary>
    public void SetTemplate(DeclaredTemplate template)
    {
        _templates.RemoveAll(x => string.Equals(x.NamePattern, template.NamePattern, StringComparison.OrdinalIgnoreCase));
        _templates.Add(template);
    }

    /// <summary>Removes a template. A ruling that items read through it goes with it. False when there was none.</summary>
    public bool RemoveTemplate(string namePattern)
    {
        if (_templates.RemoveAll(x => string.Equals(x.NamePattern, namePattern, StringComparison.OrdinalIgnoreCase)) == 0) return false;

        bool Named(string? pattern) => string.Equals(pattern, namePattern, StringComparison.OrdinalIgnoreCase);
        if (BindingRule is { } rule && (Named(rule.ModelPattern) || Named(rule.PaginatedPattern)))
        {
            SetBindingRule(new BindingRule(Named(rule.ModelPattern) ? null : rule.ModelPattern, Named(rule.PaginatedPattern) ? null : rule.PaginatedPattern));
        }

        return true;
    }

    /// <summary>True when every capability was checked and works.</summary>
    public bool IsReady => _capabilities.Count > 0 && _capabilities.All(x => x.Status == CapabilityStatus.Ok);

    private Connection() { }

    public static Connection CreateSimulator(DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(now), Kind = ConnectionKind.Simulator, DisplayName = "Demo fleet", CreatedAt = now };

    public static Connection CreateAzureCli(Guid? tenantId, string? account, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            Kind = ConnectionKind.AzureCli,
            DisplayName = "Power BI",
            TenantId = tenantId,
            Account = account,
            CreatedAt = now,
        };

    /// <param name="protectedSecret">The secret, already encrypted. Null when the server holds it in its configuration.</param>
    public static Connection CreateServicePrincipal(Guid tenantId, Guid clientId, string? protectedSecret, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            Kind = ConnectionKind.ServicePrincipal,
            DisplayName = "Power BI",
            TenantId = tenantId,
            ClientId = clientId,
            Account = clientId.ToString(),
            ProtectedSecret = protectedSecret,
            CreatedAt = now,
        };

    /// <param name="clientId">The client ID of a user-assigned identity. Null for the machine's own.</param>
    public static Connection CreateManagedIdentity(Guid? clientId, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            Kind = ConnectionKind.ManagedIdentity,
            DisplayName = "Power BI",
            ClientId = clientId,
            Account = clientId?.ToString() ?? "The server's managed identity",
            CreatedAt = now,
        };

    /// <summary>
    /// Signs in another way from now on: as another kind of identity, or as the same one with a new secret.
    /// Everything else about the connection stays: its scope, its rules and what was imported through it.
    /// </summary>
    /// <param name="signIn">A connection made the usual way for the new identity. Only how it signs in is taken from it.</param>
    public void SignInAs(Connection signIn)
    {
        if (Kind == ConnectionKind.Simulator || signIn.Kind == ConnectionKind.Simulator)
        {
            throw new InvalidOperationException("The demo fleet and a real tenant are different estates. Disconnect to connect the other.");
        }

        Kind = signIn.Kind;
        TenantId = signIn.TenantId ?? TenantId;
        ClientId = signIn.ClientId;
        Account = signIn.Account;
        ProtectedSecret = signIn.ProtectedSecret;
    }

    /// <summary>Replaces the scope with exactly these capacities.</summary>
    public void SetScope(IReadOnlyCollection<CapacityInfo> capacities)
    {
        _scope.RemoveAll(existing => capacities.All(x => x.Id != existing.CapacityId));

        foreach (var capacity in capacities.DistinctBy(x => x.Id))
        {
            if (_scope.SingleOrDefault(x => x.CapacityId == capacity.Id) is { } existing)
            {
                existing.Refresh(capacity);
            }
            else
            {
                _scope.Add(new ScopedCapacity(capacity.Id, capacity.Name, capacity.Sku, capacity.Region));
            }
        }
    }

    public void RecordCheck(IEnumerable<CapabilityResult> results, DateTimeOffset now)
    {
        _capabilities.Clear();
        _capabilities.AddRange(results);
        CheckedAt = now;
    }
}
