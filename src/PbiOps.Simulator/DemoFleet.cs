using System.Security.Cryptography;
using System.Text;
using PbiOps.Core.Fleet;
using PbiOps.Core.Usage;

namespace PbiOps.Simulator;

/// <summary>
/// A made-up Power BI estate with the shape of a real one: one workspace per
/// customer in each environment, mostly paginated reports, a set of standard
/// reports that most customers have and a few do not, a few reports customers
/// built for themselves, and the odd irregularity. Every name is invented. The same fleet is produced every time.
/// </summary>
public static class DemoFleet
{
    public const int CustomerCount = 500;
    public const int UatCustomerCount = 60;

    /// <summary>What follows the workspace's name in the name of the connection its semantic models read through.</summary>
    public const string ModelConnection = "-Warehouse";

    /// <summary>What follows the workspace's name in the name of the connection its paginated reports read through.</summary>
    public const string PaginatedConnection = "-Reports";

    /// <summary>An ending a few connections were given before the fleet settled on its names.</summary>
    public const string OldConnection = "-Legacy";

    /// <summary>What a customer's workspace is called in an environment: "PROD_AlderLogistics".</summary>
    public static string WorkspaceName(string environment, string customer) => $"{environment}_{customer}";

    /// <summary>
    /// What IDs and random draws are derived from. It is the first form workspace names had, kept so that
    /// renaming the workspaces gave no invented item a new ID.
    /// </summary>
    private static string Key(string environment, string customer) => $"DEMO-{environment}-{customer}";

    private static string Key(string workspaceName) =>
        workspaceName.Split('_', 2) is [var environment, var customer] && environment is "PROD" or "UAT" ? Key(environment, customer) : workspaceName;

    public static readonly CapacityInfo Production = new(
        Id("capacity:prod"), "demo-production", "A2", "West Europe", "Active", null, CapacityRight.Admin);

    public static readonly CapacityInfo Uat = new(
        Id("capacity:uat"), "demo-uat", "A1", "West Europe", "Active", null, CapacityRight.Admin);

    /// <summary>
    /// A capacity nothing has been put on yet. Choosing it alone is how the demo shows
    /// what PBI-Ops does when it starts from nothing and builds the fleet itself.
    /// </summary>
    public static readonly CapacityInfo Empty = new(
        Id("capacity:empty"), "demo-empty", "A1", "West Europe", "Active", null, CapacityRight.Admin);

    /// <summary>Every demo capacity, in the order they are listed.</summary>
    public static IReadOnlyList<CapacityInfo> Capacities { get; } = [Production, Uat, Empty];

    private static readonly string[] First =
    [
        "Alder", "Birch", "Cinder", "Dune", "Ember", "Fjord", "Garnet", "Harbor", "Iris", "Juniper",
        "Kestrel", "Larch", "Marlow", "Nettle", "Orchard", "Pike", "Quarry", "Rowan", "Sable", "Thistle",
        "Umber", "Vale", "Wren", "Yarrow", "Zephyr",
    ];

    private static readonly string[] Second =
    [
        "Logistics", "Dental", "Analytics", "Freight", "Clinics", "Supply", "Foods", "Energy", "Outfitters", "Robotics",
        "Insurance", "Hotels", "Pharma", "Motors", "Media", "Retail", "Marine", "Builders", "Labs", "Finance",
    ];

    private static readonly string[] Subjects =
    [
        "Sales", "Revenue", "Orders", "Inventory", "Customers", "Suppliers", "Shipping", "Returns", "Finance", "Budget",
        "Forecast", "Staffing", "Payroll", "Projects", "Assets", "Maintenance", "Quality", "Compliance", "Support", "Usage",
        "Billing", "Contracts", "Pricing", "Margin", "Capacity",
    ];

    private static readonly string[] Documents = ["Summary", "Detail", "Statement", "Listing"];

    /// <summary>
    /// Reports only some customers bought. The same customers have all of them, which is what a pack
    /// looks like in an estate before anyone has named it.
    /// </summary>
    public static IReadOnlyList<string> AddOnReports { get; } =
        ["Premium-Benchmark-Summary", "Premium-Benchmark-Detail", "Premium-Trends-Summary", "Premium-Trends-Detail"];

    private static readonly DateTimeOffset Epoch = new(2026, 1, 12, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Customer names in a fixed, shuffled order. The workspace form has no spaces.</summary>
    public static IReadOnlyList<string> Customers { get; } = BuildCustomers();

    /// <summary>The standard items, in order of how widely they are deployed.</summary>
    public static IReadOnlyList<CatalogItem> Catalog { get; } = BuildCatalog();

    public sealed record CatalogItem(string Name, ReportKind Kind, bool HasModel, double Coverage);

    public static IEnumerable<WorkspaceInfo> Workspaces(Guid capacityId)
    {
        if (capacityId == Production.Id)
        {
            for (var i = 0; i < CustomerCount; i++)
            {
                foreach (var workspace in CustomerWorkspaces(Production, "PROD", i)) yield return workspace;
            }
        }
        else if (capacityId == Uat.Id)
        {
            for (var i = 0; i < UatCustomerCount; i++)
            {
                foreach (var workspace in CustomerWorkspaces(Uat, "UAT", i)) yield return workspace;
            }
        }
    }

    public static int WorkspaceCount(Guid capacityId) => Workspaces(capacityId).Count();

    /* ------------------------- Gateways, connections, lineage, refresh ------------------------- */

    public static readonly GatewayInfo ProductionGateway = new(Id("gateway:prod"), "demo-gateway-prod", "OnPremises");
    public static readonly GatewayInfo UatGateway = new(Id("gateway:uat"), "demo-gateway-uat", "OnPremises");

    /// <summary>A gateway no demo capacity uses, as a tenant always has: it must never be stored.</summary>
    public static readonly GatewayInfo UnrelatedGateway = new(Id("gateway:other"), "other-team-gateway", "OnPremises");

    public static IReadOnlyList<GatewayInfo> Gateways { get; } = [ProductionGateway, UatGateway, UnrelatedGateway];

    private static (GatewayInfo Gateway, string Environment, int Count) Estate(Guid capacityId) =>
        capacityId == Production.Id ? (ProductionGateway, "PROD", CustomerCount)
        : capacityId == Uat.Id ? (UatGateway, "UAT", UatCustomerCount)
        : (UnrelatedGateway, "", 0);

    /// <summary>Two connections per customer: SQL Server for semantic models, ODBC for paginated reports.</summary>
    public static IEnumerable<DataConnectionInfo> Connections(Guid capacityId)
    {
        var (gateway, environment, count) = Estate(capacityId);
        for (var i = 0; i < count; i++)
        {
            var workspace = WorkspaceName(environment, Customers[i]);
            var key = Key(environment, Customers[i]);
            var database = $"{Customers[i].ToLowerInvariant()}_{environment.ToLowerInvariant()}";

            // Now and then a connection was never created, or was created twice under an old name.
            if (i % 113 != 57)
            {
                yield return new DataConnectionInfo(
                    Id($"connection:{key}:models"), gateway.Id, workspace + ModelConnection, "Sql",
                    $"demo-sql.internal;{database}", "Basic", "OnPremisesGateway");
            }

            if (i % 127 != 31)
            {
                yield return new DataConnectionInfo(
                    Id($"connection:{key}:paginated"), gateway.Id, workspace + PaginatedConnection, "Odbc",
                    $"dsn=DemoWarehouse;database={database}", "Basic", "OnPremisesGateway");
            }

            if (i % 149 == 12)
            {
                yield return new DataConnectionInfo(
                    Id($"connection:{key}:old"), gateway.Id, workspace + OldConnection, "Odbc",
                    $"dsn=DemoWarehouse;database={database}", "Basic", "OnPremisesGateway");
            }
        }
    }

    /// <summary>Connections that belong to another team's gateway. Listed by the source, never stored.</summary>
    public static IEnumerable<DataConnectionInfo> UnrelatedConnections() =>
        Enumerable.Range(1, 12).Select(i => new DataConnectionInfo(
            Id($"connection:other:{i}"), UnrelatedGateway.Id, $"other-team-{i}", "Sql", $"other-sql.internal;db{i}", "OAuth2", "OnPremisesGateway"));

    /// <summary>Each semantic model reads from its customer's SQL Server connection.</summary>
    public static IEnumerable<ModelDatasourceInfo> ModelDatasources(Guid capacityId)
    {
        var (gateway, environment, _) = Estate(capacityId);
        foreach (var workspace in Workspaces(capacityId))
        {
            var customer = workspace.Name[(environment.Length + 1)..];
            var database = $"{customer.ToLowerInvariant()}_{environment.ToLowerInvariant()}";
            foreach (var model in workspace.SemanticModels)
            {
                yield return new ModelDatasourceInfo(model.Id, Id($"connection:{Key(workspace.Name)}:models"), gateway.Id, "Sql", "demo-sql.internal", database);
            }
        }
    }

    /// <summary>
    /// Refreshable models refresh nightly. A customer has some twenty of them, so the rates per model are
    /// kept low: a few customers in a hundred have a failed refresh, a few more a schedule switched off.
    /// </summary>
    /// <summary>The clock refresh times are told by. The demo's models refresh every night, so their last refresh follows today.</summary>
    public static TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// The last refresh of every model that refreshes. Most refresh every night between one and five in the morning (UTC).
    /// About one customer in twenty has a model that refreshes only on Mondays, and a model whose schedule is off last
    /// refreshed weeks ago: those are the customers whose data is older than a day.
    /// </summary>
    public static IEnumerable<RefreshInfo> RefreshStates(Guid capacityId)
    {
        var now = Clock.GetUtcNow();
        var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        foreach (var workspace in Workspaces(capacityId))
        {
            var weekly = new Random(Seed($"refresh-weekly:{Key(workspace.Name)}")).NextDouble() < 0.05;
            var first = true;
            foreach (var model in workspace.SemanticModels.Where(x => x.IsRefreshable))
            {
                var random = new Random(Seed($"refresh:{model.Id}"));
                var failed = random.NextDouble() < 0.0015;
                var scheduled = random.NextDouble() >= 0.004;

                var started = midnight.AddHours(1).AddMinutes(random.Next(0, 240));
                if (started > now) started = started.AddDays(-1);
                if (!scheduled) started = started.AddDays(-random.Next(9, 40));
                else if (weekly && first) started = started.AddDays(-(((int)started.DayOfWeek + 6) % 7));
                first = false;

                yield return new RefreshInfo(model.Id, failed ? "Failed" : "Completed", started, started.AddMinutes(random.Next(1, 20)), scheduled);
            }
        }
    }

    private static IEnumerable<WorkspaceInfo> CustomerWorkspaces(CapacityInfo capacity, string environment, int index)
    {
        var customer = Customers[index];
        var random = new Random(Seed($"{environment}:{customer}"));

        // A few customers were created but never got their reports: a half-finished onboarding.
        var halfOnboarded = index % 97 == 41;
        // One customer in five bought the add-on. Now and then one of its reports was never published.
        var addOn = halfOnboarded || index % 5 != 2 ? 0 : index % 35 == 2 ? AddOnReports.Count - 1 : AddOnReports.Count;
        yield return Workspace(capacity, WorkspaceName(environment, customer), Key(environment, customer), random, halfOnboarded, addOn);
    }

    /// <param name="addOn">How many of the add-on's reports this customer has.</param>
    /// <param name="key">What its IDs are derived from.</param>
    private static WorkspaceInfo Workspace(CapacityInfo capacity, string name, string key, Random random, bool empty, int addOn)
    {
        var reports = new List<ReportInfo>();
        var models = new List<SemanticModelInfo>();

        if (!empty)
        {
            foreach (var item in Catalog)
            {
                if (random.NextDouble() >= item.Coverage) continue;

                // Most customers got a release on the same day; the rest drifted over the following weeks.
                var modified = random.NextDouble() < 0.35 ? Epoch : Epoch.AddDays(random.Next(1, 300)).AddMinutes(random.Next(0, 600));

                Guid? modelId = null;
                if (item.HasModel)
                {
                    modelId = Id($"{key}:model:{item.Name}");
                    // A handful of models are imported once and never refreshed.
                    var refreshable = random.NextDouble() < 0.92;
                    models.Add(new SemanticModelInfo(modelId.Value, item.Name, refreshable, modified.AddDays(-random.Next(0, 200))));
                }

                reports.Add(new ReportInfo(Id($"{key}:report:{item.Name}"), item.Name, item.Kind, modelId, modified));
            }
        }

        // Nothing here is drawn at random, so the rest of the fleet is the same with or without the add-on.
        reports.AddRange(AddOnReports.Take(addOn).Select(report =>
            new ReportInfo(Id($"{key}:report:{report}"), report, ReportKind.Paginated, null, Epoch.AddDays(120))));

        var access = Access(key, random);

        // A few customers have built reports of their own, which no other customer has.
        if (random.NextDouble() < 0.64 && random.NextDouble() < 0.04)
        {
            var count = random.Next(1, 6);
            for (var i = 1; i <= count; i++)
            {
                var subject = Subjects[random.Next(Subjects.Length)];
                reports.Add(new ReportInfo(
                    Id($"{key}:report:own-{i}"), $"{OwnReportPrefix}{subject}-{i}", ReportKind.Paginated, null,
                    Epoch.AddDays(random.Next(1, 300))));
            }
        }

        return new WorkspaceInfo(Id($"workspace:{key}"), capacity.Id, name, "Active", reports, models, access);
    }

    /// <summary>What the name of a report a customer built for itself starts with.</summary>
    public const string OwnReportPrefix = "Own-";

    private static List<WorkspaceAccessInfo> Access(string workspace, Random random)
    {
        var access = new List<WorkspaceAccessInfo>
        {
            new(Id("principal:service").ToString(), "PBI-Ops Demo Service", PrincipalKind.App, "Admin"),
            new(Id("principal:admins").ToString(), "Reporting Admins", PrincipalKind.Group, "Admin"),
            new(OperatorId.ToString(), "Demo Operator", PrincipalKind.User, "Admin", OperatorId),
        };

        // Now and then someone was added by hand.
        if (random.NextDouble() < 0.015)
        {
            var guest = Id($"principal:guest:{workspace}");
            access.Add(new(guest.ToString(), GuestName, PrincipalKind.User, "Viewer", guest));
        }

        return access;
    }

    /// <summary>A paginated report's definition as the demo's Power BI would hand it out: a small one, with one parameter.</summary>
    public static byte[] Definition(string name) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
          <Description>{System.Security.SecurityElement.Escape(name)}, from the demo fleet</Description>
          <ReportParameters>
            <ReportParameter Name="Month">
              <DataType>String</DataType>
              <Prompt>Month</Prompt>
            </ReportParameter>
          </ReportParameters>
          <Body><Height>2in</Height></Body>
        </Report>
        """);

    /* ------------------------- Subscriptions ------------------------- */

    /// <summary>The person who runs the demo fleet. They have access to every workspace.</summary>
    public static Guid OperatorId { get; } = Id("principal:operator");

    /// <summary>Someone added to a workspace by hand.</summary>
    public const string GuestName = "Guest Analyst";

    /// <summary>
    /// The Power BI subscriptions one person owns, among the given workspaces. The demo operator emails a statement to about
    /// one customer in four; now and then one is switched off, has ended, or ends within days. Someone added to a workspace
    /// by hand subscribed to one of the customer's reports. The same every time it is asked on the same day.
    /// </summary>
    public static IEnumerable<SubscriptionInfo> Subscriptions(IReadOnlyList<WorkspaceInfo> workspaces, Guid personId)
    {
        var today = new DateTimeOffset(Clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        if (personId == OperatorId)
        {
            foreach (var workspace in workspaces)
            {
                var random = new Random(Seed($"subscription:{Key(workspace.Name)}"));
                if (random.NextDouble() < 0.25 && Subscribed(workspace, personId, random, today) is { } subscription) yield return subscription;
            }

            yield break;
        }

        foreach (var workspace in workspaces.Where(x => x.Access.Any(a => a.GraphId == personId)))
        {
            var random = new Random(Seed($"subscription:{personId}:{Key(workspace.Name)}"));
            if (Subscribed(workspace, personId, random, today) is { } subscription)
            {
                // Theirs is new, so it runs for a year.
                yield return subscription with { Enabled = true, EndsAt = today.AddDays(300) };
            }
        }
    }

    private static SubscriptionInfo? Subscribed(WorkspaceInfo workspace, Guid personId, Random random, DateTimeOffset today)
    {
        // A statement if the customer has one, otherwise any paginated report.
        var paginated = workspace.Reports.Where(x => x.Kind == ReportKind.Paginated).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        var statements = paginated.Where(x => x.Name.EndsWith("-Statement", StringComparison.Ordinal)).ToList();
        var choices = statements.Count > 0 ? statements : paginated;
        if (choices.Count == 0) return null;
        var report = choices[random.Next(choices.Count)];

        var enabled = random.NextDouble() >= 0.03;
        var end = random.NextDouble();
        var endsAt = end < 0.03 ? today.AddDays(-random.Next(3, 60))
            : end < 0.05 ? today.AddDays(random.Next(2, 13))
            : today.AddDays(random.Next(60, 330));
        var frequency = (random.Next(3)) switch { 0 => "Daily", 1 => "Weekly", _ => "Monthly" };
        var format = random.NextDouble() < 0.7 ? "PDF" : "XLSX";

        // Power BI names a subscription after its report; now and then someone gave it a name of their own.
        var subject = report.Name.Split('-') is { Length: >= 3 } parts ? parts[1].ToLowerInvariant() : "report";
        var title = random.NextDouble() < 0.7 ? report.Name : $"{frequency} {subject} statement";

        return new SubscriptionInfo(
            Id($"subscription:{workspace.Id}:{personId}:{report.Id}"), personId, report.Id, title, enabled,
            frequency, format, Epoch.AddDays(random.Next(0, 200)), endsAt);
    }

    /* ------------------------- Usage ------------------------- */

    /// <summary>Standard reports that nobody opens, so the demo shows what usage is for.</summary>
    public static IReadOnlyList<string> NeverOpened { get; } = ["Standard-Budget-Listing", "Assets-Analysis"];

    /// <summary>
    /// How often the reports of one workspace were opened on one day, as the activity log would count it. The same
    /// every time it is asked. About one customer in twelve opens nothing at all, and weekends are quiet.
    /// </summary>
    public static IEnumerable<ReportViews> Views(WorkspaceInfo workspace, DateOnly day)
    {
        var customer = new Random(Seed($"usage:{Key(workspace.Name)}"));
        var activity = customer.NextDouble() < 0.08 ? 0 : 0.3 + customer.NextDouble() * 0.7;
        if (workspace.CapacityId == Uat.Id) activity *= 0.5;
        if (activity == 0) yield break;

        var weekday = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0.15 : 1;
        foreach (var report in workspace.Reports)
        {
            var random = new Random(Seed($"usage:{report.Id}:{day.DayNumber}"));
            // Most reports are opened now and then, not every day: a paginated statement is read when it is due.
            var views = Draw(random, 0.4 * activity * Popularity(report.Name) * weekday);
            if (views == 0) continue;
            var viewers = Math.Clamp((int)Math.Round(views / (1.5 + random.NextDouble() * 2)), 1, views);
            yield return new ReportViews(report.Id, workspace.Id, views, viewers);
        }
    }

    /// <summary>How much a report is opened compared with others: a few never, many rarely, the rest often.</summary>
    private static double Popularity(string name)
    {
        if (NeverOpened.Contains(name, StringComparer.OrdinalIgnoreCase)) return 0;
        var share = new Random(Seed($"popularity:{name}")).NextDouble();
        return share < 0.3 ? 0.05 : share;
    }

    /// <summary>A count drawn around a mean, as visits to a page come: mostly near it, now and then far off.</summary>
    private static int Draw(Random random, double mean)
    {
        if (mean <= 0) return 0;
        var limit = Math.Exp(-mean);
        var count = 0;
        for (var p = random.NextDouble(); p > limit; p *= random.NextDouble()) count++;
        return count;
    }

    private static List<string> BuildCustomers()
    {
        var names = First.SelectMany(a => Second.Select(b => a + b)).ToList();
        var random = new Random(20261121);
        for (var i = names.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (names[i], names[j]) = (names[j], names[i]);
        }

        return names;
    }

    private static List<CatalogItem> BuildCatalog()
    {
        var items = new List<CatalogItem>();

        // Interactive reports, each on a semantic model of the same name.
        for (var i = 0; i < Subjects.Length; i++)
        {
            items.Add(new CatalogItem($"{Subjects[i]}-Analysis", ReportKind.PowerBi, HasModel: true, Coverage: CoverageAt(i, Subjects.Length)));
        }

        // Paginated reports: the bulk of the estate.
        var paginated = Subjects.Take(15).SelectMany(s => Documents.Select(d => $"Standard-{s}-{d}")).ToList();
        for (var i = 0; i < paginated.Count; i++)
        {
            var coverage = CoverageAt(i, paginated.Count);
            items.Add(new CatalogItem(paginated[i], ReportKind.Paginated, HasModel: false, coverage));

            // Every fifth paginated report carries a subreport, deployed alongside it.
            if (i % 5 == 0)
            {
                items.Add(new CatalogItem($"{paginated[i]}-SUB1", ReportKind.Paginated, HasModel: false, coverage));
            }
        }

        return items;
    }

    /// <summary>The first two thirds are everywhere, the next stretch is missing here and there, the tail is rare.</summary>
    private static double CoverageAt(int index, int count)
    {
        var position = (double)index / count;
        if (position < 0.6) return 1.0;
        if (position < 0.92) return 0.97 - (position - 0.6) * 0.15;
        return 0.22;
    }

    /// <summary>The ID of something a plan creates in the demo fleet: the same name always gets the same ID.</summary>
    internal static Guid CreatedId(string key) => Id("created:" + key);

    private static Guid Id(string key) =>
        // The seed is the project's first name. Changing it would give every invented item a new ID.
        new(SHA256.HashData(Encoding.UTF8.GetBytes("pbi-fleet-demo:" + key)).AsSpan(0, 16));

    private static int Seed(string key) => BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
