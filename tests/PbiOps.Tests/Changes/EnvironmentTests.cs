using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Customers;
using PbiOps.Core.Findings;

namespace PbiOps.Tests.Changes;

/// <summary>
/// A fleet whose customers live in more than one environment. A release goes to one environment at a time
/// and is promoted to the next; what a customer should have, it should have in each environment it is in;
/// and nothing meant for one environment is pointed at another's connection.
/// </summary>
public sealed class EnvironmentTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly NamingRule Rule = new([new NamingPrefix("ACME-PROD-", "PROD"), new NamingPrefix("ACME-UAT-", "UAT")]);

    /// <summary>Alder and Birch in production; Alder and Cedar also in UAT. Every workspace has the standard items and its own two connections.</summary>
    private static PlanningFacts TwoEnvironments(IReadOnlyDictionary<CatalogKey, PlanRelease>? releases = null, IReadOnlyList<Finding>? findings = null)
    {
        var prod = Facts.Build(["Alder", "Birch", "Cedar"], releases: releases, rule: Rule, findings: findings);
        var cedar = prod.Customers.Single(x => x.Name == "Cedar").Id;
        var cedarProd = prod.Workspaces.Single(x => x.CustomerId == cedar).Id;

        var workspaces = prod.Workspaces.Where(x => x.Id != cedarProd).Select(x => x with { Environment = "PROD" }).ToList();
        var items = prod.Items.Where(x => x.WorkspaceId != cedarProd).ToList();
        var connections = prod.Connections.Where(x => !x.CustomerIds.Contains(cedar)).ToList();
        var sources = prod.ModelSources.Where(x => items.Any(i => i.Id == x.ModelId)).ToList();
        var access = prod.Access.Where(x => x.Key != cedarProd).ToDictionary(x => x.Key, x => x.Value);

        foreach (var customer in prod.Customers.Where(x => x.Name is "Alder" or "Cedar"))
        {
            var name = $"ACME-UAT-{customer.Name}";
            var main = new PlanWorkspace(Facts.Id("workspace:" + name), name, Facts.Capacity.Id, customer.Id, "UAT");
            workspaces.Add(main);
            access[main.Id] = [Facts.Admins, Facts.Service];
            var model = new PlanItem(Facts.Id(name + ":model"), main.Id, Facts.DashboardModel.Name, CatalogKind.SemanticModel);
            items.AddRange([new PlanItem(Facts.Id(name + ":report"), main.Id, Facts.Dashboard.Name, CatalogKind.PowerBiReport), model,
                new PlanItem(Facts.Id(name + ":statement"), main.Id, Facts.Statement.Name, CatalogKind.PaginatedReport)]);
            var postgres = new PlanConnection(Facts.Id(name + ":pg"), name + "-Warehouse", "PostgreSql", Facts.Gateway.Id, "db;uat", "Basic", [customer.Id], "-Warehouse");
            connections.Add(postgres);
            connections.Add(new PlanConnection(Facts.Id(name + ":odbc"), name + "-Reports", "Odbc", Facts.Gateway.Id, "dsn;uat", "Basic", [customer.Id], "-Reports"));
            sources.Add(new PlanModelSource(model.Id, postgres.Id));
        }

        return prod with { Workspaces = workspaces, Items = items, Connections = connections, ModelSources = sources, Access = access };
    }

    private static Release ReleaseOf(CatalogKey key, string version = "2.0") =>
        Release.Create(Guid.NewGuid(), key, version, key.Name + ".rdl", 10, version, "owner@example.com", Now);

    [Fact]
    public void Environments_are_put_in_the_order_a_release_moves_through_them_unless_the_operator_says_otherwise()
    {
        EnvironmentOrder.Sort(["PROD", "dev", "UAT", "Test", null, "uat", " "]).ShouldBe(["dev", "Test", "UAT", "PROD"]);
        // A name nobody knows goes before production, where a mistake costs least.
        EnvironmentOrder.Sort(["PROD", "Blue", "DEV"]).ShouldBe(["DEV", "Blue", "PROD"]);

        // What the operator stated is kept as stated; an environment that appeared since is fitted in where it usually goes.
        EnvironmentOrder.Sort(["PROD", "UAT", "DEV"], ["prod", "uat"]).ShouldBe(["DEV", "PROD", "UAT"]);
        EnvironmentOrder.Sort(["PROD", "UAT"], ["PROD", "UAT", "Gone"]).ShouldBe(["PROD", "UAT"]);

        IReadOnlyList<string> order = ["DEV", "UAT", "PROD"];
        (EnvironmentOrder.Before(order, "uat"), EnvironmentOrder.After(order, "UAT")).ShouldBe(("DEV", "PROD"));
        (EnvironmentOrder.Before(order, "DEV"), EnvironmentOrder.After(order, "PROD"), EnvironmentOrder.After(order, null), EnvironmentOrder.Before(order, "Other"))
            .ShouldBe((null, null, null, null));
    }

    [Fact]
    public void A_customer_has_a_main_workspace_in_each_environment_it_is_in()
    {
        var facts = TwoEnvironments();
        var id = facts.Customers.ToDictionary(x => x.Name, x => x.Id);

        facts.Environments.ShouldBe(["UAT", "PROD"]);
        facts.SeveralEnvironments.ShouldBeTrue();
        facts.MainsOf(id["Alder"]).Select(x => x.Name).ShouldBe(["ACME-UAT-Alder", "ACME-PROD-Alder"]);
        facts.Mains("uat").Values.Select(x => x.Name).Order().ShouldBe(["ACME-UAT-Alder", "ACME-UAT-Cedar"]);
        facts.Mains("PROD").Keys.Order().ShouldBe(new[] { id["Alder"], id["Birch"] }.Order());
        facts.Main(id["Birch"], "UAT").ShouldBeNull();
        // Stated the other way round, the order follows.
        (facts with { EnvironmentOrder = ["PROD", "UAT"] }).Environments.ShouldBe(["PROD", "UAT"]);

        // A fleet whose naming rule names no environment is one environment, and nothing asks which.
        var one = Facts.Build(["Alder"]);
        (one.Environments.Count, one.SeveralEnvironments, one.Mains().Count).ShouldBe((0, false, 1));
    }

    [Fact]
    public void A_rollout_goes_to_one_environment_and_points_each_report_at_that_environments_connection()
    {
        var facts = TwoEnvironments();
        var release = ReleaseOf(Facts.Statement);

        RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, null, null, null, null)).Errors["environment"]
            .ShouldBe(["Say which environment it goes to: UAT, PROD."]);
        RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, null, null, null, null, Environment: "DEV")).Errors["environment"]
            .ShouldBe(["There is no environment called DEV. Choose one of UAT, PROD."]);

        var uat = RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, RolloutTarget.EveryCustomer, null, null, null, Environment: "uat")).Draft!;
        uat.Title.ShouldBe("Roll out Standard-Statement 2.0 to 2 customers in UAT");
        uat.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.WorkspaceName).ShouldBe(["ACME-UAT-Alder", "ACME-UAT-Cedar"]);
        // Alder has connections in both environments. In UAT only the UAT ones are its own.
        uat.Steps.Select(x => x.Operation).OfType<BindToConnection>().Select(x => x.ConnectionName).ShouldBe(["ACME-UAT-Alder-Reports", "ACME-UAT-Cedar-Reports"]);
        uat.Notes.ShouldNotContain(x => x.Contains("no workspace"), "Birch is not in UAT, and is not missing from it");

        var prod = RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, null, null, null, null, Environment: "PROD")).Draft!;
        prod.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.WorkspaceName).ShouldBe(["ACME-PROD-Alder", "ACME-PROD-Birch"]);
        prod.Steps.Select(x => x.Operation).OfType<BindToConnection>().ShouldAllBe(x => x.ConnectionName.StartsWith("ACME-PROD-"));

        // One customer, named, in an environment it is not in: there is nowhere to publish to.
        var birch = facts.Customers.Single(x => x.Name == "Birch").Id;
        RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, null, null, null, null, birch, "UAT")).Errors["customerId"]
            .ShouldBe(["That customer has no workspace in UAT to publish to."]);

        // With one environment nothing has to be said, and nothing is added to what the plan is called.
        RolloutPlanner.Plan(Facts.Build(["Alder"]), release, new RolloutRequest(release.Id, null, null, null, null)).Draft!.Title
            .ShouldBe("Roll out Standard-Statement 2.0 to 1 customer");
    }

    [Fact]
    public void A_models_report_stays_on_the_connection_its_own_environment_reads_through()
    {
        var facts = TwoEnvironments();
        var release = ReleaseOf(Facts.Dashboard);

        var uat = RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, null, null, null, null, Environment: "UAT")).Draft!;

        uat.Steps.Select(x => x.Operation).OfType<BindToConnection>().Select(x => x.ConnectionName)
            .ShouldBe(["ACME-UAT-Alder-Warehouse", "ACME-UAT-Cedar-Warehouse"]);
    }

    [Fact]
    public void What_a_customer_should_have_it_should_have_in_each_environment()
    {
        var facts = TwoEnvironments();
        var id = facts.Customers.ToDictionary(x => x.Name, x => x.Id);
        var expected = new Expectations([Facts.Statement], []);
        List<CustomerItem> items =
        [
            new(id["Alder"], Facts.Statement, null, "PROD"),
            new(id["Birch"], Facts.Statement, null, "PROD"),
            new(id["Cedar"], Facts.Dashboard, null, "UAT"),
        ];
        List<Seat> seats = [new(id["Alder"], "PROD"), new(id["Alder"], "UAT"), new(id["Birch"], "PROD"), new(id["Cedar"], "UAT")];

        var missing = expected.MissingIn(items, seats);

        // Alder has it in production and not in UAT: that is missing in UAT, not "has it".
        missing[id["Alder"]].ShouldBe([new MissingItem(Facts.Statement, "UAT")]);
        missing[id["Birch"]].ShouldBeEmpty();
        missing[id["Cedar"]].ShouldBe([new MissingItem(Facts.Statement, "UAT")]);
    }

    [Fact]
    public void A_repair_publishes_what_is_missing_into_the_environment_it_is_missing_in()
    {
        var customers = TwoEnvironments().Customers;
        var alder = customers.Single(x => x.Name == "Alder");
        List<Finding> findings = [new(FindingRules.MissingStandard, FindingSeverity.Warning, "customer", alder.Id.ToString(), alder.Name, alder.Id, "Something is missing.")];
        var facts = TwoEnvironments(Facts.Released(Facts.Statement), findings);
        var uat = facts.Workspaces.Single(x => x.Name == "ACME-UAT-Alder");
        facts = facts with { Items = [.. facts.Items.Where(x => !(x.WorkspaceId == uat.Id && x.Name == Facts.Statement.Name))] };

        var draft = RepairPlanner.Plan(facts, new RepairRequest([FindingRules.MissingStandard], null)).Draft!;

        var publish = draft.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldHaveSingleItem();
        (publish.WorkspaceName, publish.ItemName).ShouldBe(("ACME-UAT-Alder", Facts.Statement.Name));
        draft.Steps.Select(x => x.Operation).OfType<BindToConnection>().ShouldHaveSingleItem().ConnectionName.ShouldBe("ACME-UAT-Alder-Reports");
    }

    [Fact]
    public void A_missing_item_says_which_environment_it_is_missing_in()
    {
        var alder = Guid.NewGuid();
        var invoice = new CatalogKey("Invoice", CatalogKind.PaginatedReport);
        var totals = new CatalogKey("Totals", CatalogKind.PaginatedReport);
        var facts = new FleetFacts(
            new Dictionary<Guid, string> { [alder] = "Alder" },
            [new WorkspaceFact(Guid.NewGuid(), "ACME-PROD-Alder", alder, 5), new WorkspaceFact(Guid.NewGuid(), "ACME-UAT-Alder", alder, 5)],
            [], new Dictionary<Guid, List<CatalogKey>> { [alder] = [invoice, totals] }, [], [], [], new HashSet<Guid>(), RefreshWasRead: true, [])
        {
            MissingWhere = new Dictionary<Guid, IReadOnlyDictionary<CatalogKey, string>>
            {
                [alder] = new Dictionary<CatalogKey, string> { [invoice] = "UAT", [totals] = "PROD and UAT" },
            },
        };

        FindingRules.Evaluate(facts).ShouldHaveSingleItem().Text.ShouldBe("2 standard items are missing: Invoice (in UAT), Totals (in PROD and UAT).");
    }

    [Fact]
    public void A_release_that_has_not_been_in_the_environment_before_is_said_before_it_goes_further()
    {
        var facts = TwoEnvironments();
        var content = ReleaseReviewTests.Rdl();
        var release = ReleaseOf(Facts.Statement);
        IReadOnlyList<ReleaseCheck> Check(PlanningFacts with, string? environment) =>
            ReleaseChecks.Run(with, release, ReleaseInspector.Read(CatalogKind.PaginatedReport, content), null, null, [], environment);

        // Going to the first environment there is nothing before it, so nothing to say.
        Check(facts, "UAT").ShouldNotContain(x => x.Code == ReleaseChecks.Promotion);
        Check(facts, null).ShouldNotContain(x => x.Code == ReleaseChecks.Promotion);

        Check(facts, "PROD").Single(x => x.Code == ReleaseChecks.Promotion).ShouldBe(new(ReleaseChecks.Promotion, CheckStatus.Warning, "Where it has been",
            "No plan has published this release in UAT, which comes before PROD. Rolling it out in UAT first shows what it does before it reaches PROD."));

        var uat = facts.Workspaces.Single(x => x.Name == "ACME-UAT-Alder");
        var published = facts with { Publications = [new Publication(Guid.NewGuid(), PlanKind.Rollout, 1, uat.Id, Facts.Statement, release.Id, "2.0", true, Now)] };
        Check(published, "PROD").Single(x => x.Code == ReleaseChecks.Promotion).ShouldBe(new(ReleaseChecks.Promotion, CheckStatus.Ok, "Where it has been",
            "A plan published this release to 1 customer in UAT, which comes before PROD."));

        // The other checks look only at the customers in the environment it goes to, and name them plainly.
        var prodOnly = Check(facts, "PROD").Single(x => x.Code == ReleaseChecks.Connection);
        prodOnly.Text.ShouldBe("For each of the 2 customers that would get it, the connection to point it at is known.");
        // Looked at everywhere at once, a customer counts once for each environment it is in.
        Check(facts, null).Single(x => x.Code == ReleaseChecks.Connection).Text.ShouldBe("For each of the 4 customers that would get it, the connection to point it at is known.");
    }

    [Fact]
    public void A_customer_that_exists_can_be_set_up_in_an_environment_it_is_not_in_yet()
    {
        var facts = TwoEnvironments();

        var draft = OnboardingPlanner.Plan(facts, new OnboardRequest("Birch", null, "ACME-UAT-", null)).Draft!;

        draft.Title.ShouldBe("Onboard Birch in UAT");
        draft.Steps.Select(x => x.Operation).OfType<CreateWorkspace>().ShouldHaveSingleItem().WorkspaceName.ShouldBe("ACME-UAT-Birch");
        draft.Notes.ShouldContain("Birch is a customer already, in PROD. This sets it up in UAT as well.");

        // Where it is already, it cannot be set up again.
        OnboardingPlanner.Plan(facts, new OnboardRequest("birch", null, "ACME-PROD-", null)).Errors["name"].ShouldBe(["A customer of that name exists already."]);
        OnboardingPlanner.Plan(facts, new OnboardRequest("Alder", null, "ACME-UAT-", null)).Errors["name"].ShouldBe(["A customer of that name exists already."]);
    }
}
