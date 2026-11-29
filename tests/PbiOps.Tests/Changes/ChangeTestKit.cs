using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Customers;
using PbiOps.Core.Findings;
using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Changes;

/// <summary>A journal that lives in memory, for tests that do not need a database.</summary>
internal sealed class MemoryJournal : IOperationJournal
{
    public List<AppliedOperation> Entries { get; } = [];

    public Task<IReadOnlyList<AppliedOperation>> ReadAsync(Guid connectionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AppliedOperation>>([.. Entries]);

    public Task AppendAsync(Guid connectionId, AppliedOperation operation, CancellationToken cancellationToken)
    {
        Entries.Add(operation);
        return Task.CompletedTask;
    }
}

/// <summary>A small invented fleet, built by hand so each planner test can see exactly what it starts from.</summary>
internal static class Facts
{
    public static readonly PlanCapacity Capacity = new(Guid.Parse("c0000000-0000-4000-8000-000000000001"), "test-capacity");
    public static readonly PlanGateway Gateway = new(Guid.Parse("a0000000-0000-4000-8000-000000000001"), "test-gateway");
    public static readonly NamingRule Rule = new([new NamingPrefix("ACME-PROD-", "PROD")]);

    public static readonly Grant Admins = new("group-admins", "Reporting Admins", PrincipalKind.Group, "Admin");
    public static readonly Grant Service = new("app-service", "Fleet Service", PrincipalKind.App, "Admin");

    public static readonly CatalogKey Dashboard = new("Sales-Analysis", CatalogKind.PowerBiReport);
    public static readonly CatalogKey DashboardModel = new("Sales-Analysis", CatalogKind.SemanticModel);
    public static readonly CatalogKey Statement = new("Standard-Statement", CatalogKind.PaginatedReport);

    public static Guid Id(string key) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    /// <param name="customers">Customer names. Each gets a workspace, the standard items, usual access and two connections.</param>
    public static PlanningFacts Build(
        IReadOnlyList<string> customers, IReadOnlyDictionary<CatalogKey, PlanRelease>? releases = null,
        NamingRule? rule = null, bool useRule = true, IReadOnlyList<Finding>? findings = null)
    {
        var people = customers.Select(x => new PlanCustomer(Id("customer:" + x), x.ToLowerInvariant(), x)).ToList();
        var workspaces = new List<PlanWorkspace>();
        var items = new List<PlanItem>();
        var connections = new List<PlanConnection>();
        var sources = new List<PlanModelSource>();
        var access = new Dictionary<Guid, IReadOnlyList<Grant>>();

        foreach (var customer in people)
        {
            var name = $"ACME-PROD-{customer.Name}";
            var main = new PlanWorkspace(Id("workspace:" + name), name, Capacity.Id, customer.Id);
            workspaces.Add(main);
            access[main.Id] = [Admins, Service];

            var model = new PlanItem(Id(name + ":model"), main.Id, DashboardModel.Name, CatalogKind.SemanticModel);
            items.Add(new PlanItem(Id(name + ":report"), main.Id, Dashboard.Name, CatalogKind.PowerBiReport));
            items.Add(model);
            items.Add(new PlanItem(Id(name + ":statement"), main.Id, Statement.Name, CatalogKind.PaginatedReport));

            var postgres = new PlanConnection(
                Id(name + ":pg"), name + "-Warehouse", "PostgreSql", Gateway.Id, $"db.internal;{customer.Key}_prod", "Basic", [customer.Id], "-Warehouse");
            connections.Add(postgres);
            connections.Add(new PlanConnection(
                Id(name + ":odbc"), name + "-Reports", "Odbc", Gateway.Id, $"driver={{x}};server=db.internal;database={customer.Key}_prod", "Basic", [customer.Id], "-Reports"));
            sources.Add(new PlanModelSource(model.Id, postgres.Id));
        }

        return new PlanningFacts(
            people, useRule ? rule ?? Rule : null, [Capacity], [Gateway], workspaces, items, connections, sources, access,
            people.Count == 0 ? [] : [Admins, Service],
            people.Count == 0 ? [] : [Dashboard, DashboardModel, Statement],
            releases ?? new Dictionary<CatalogKey, PlanRelease>(),
            findings ?? []);
    }

    public static IReadOnlyDictionary<CatalogKey, PlanRelease> Released(params CatalogKey[] keys) =>
        keys.ToDictionary(x => x, x => new PlanRelease(Id("release:" + x), x, "1.0"));
}
