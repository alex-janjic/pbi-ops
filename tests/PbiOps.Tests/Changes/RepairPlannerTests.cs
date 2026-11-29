using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Findings;
using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Changes;

public sealed class RepairPlannerTests
{
    private static readonly string[] Twelve = [.. Enumerable.Range(1, 12).Select(i => $"Customer{i:00}")];

    private static Finding Found(string rule, string type, Guid subject, Guid? customerId) =>
        new(rule, FindingRules.Severities[rule], type, subject.ToString(), "subject", customerId, "why");

    private static PlanningFacts With(PlanningFacts facts, params Finding[] findings) => facts with { OpenFindings = findings };

    private static Guid Model(string customer) => Facts.Id($"ACME-PROD-{customer}:model");

    private static Guid Workspace(string customer) => Facts.Id($"workspace:ACME-PROD-{customer}");

    [Fact]
    public void A_failed_refresh_is_started_again_and_a_schedule_is_switched_back_on()
    {
        var facts = Facts.Build(Twelve);
        var (a, b) = (facts.Customers[0], facts.Customers[1]);

        var draft = RepairPlanner.Plan(With(facts,
            Found(FindingRules.ScheduleOff, "model", Model("Customer02"), b.Id),
            Found(FindingRules.RefreshFailed, "model", Model("Customer01"), a.Id)), new RepairRequest(null, null)).Draft!;

        draft.Title.ShouldBe("Repair 2 findings across 2 customers");
        draft.Steps.Select(x => (x.Operation, x.CustomerId, x.CustomerName)).ShouldBe(
        [
            (new RefreshModel(Workspace("Customer01"), "ACME-PROD-Customer01", Model("Customer01"), "Sales-Analysis"), a.Id, "Customer01"),
            (new EnableRefreshSchedule(Workspace("Customer02"), "ACME-PROD-Customer02", Model("Customer02"), "Sales-Analysis"), b.Id, "Customer02"),
        ]);
        draft.Notes.ShouldHaveSingleItem().ShouldEndWith("It removes nothing.");
    }

    [Fact]
    public void A_missing_standard_report_is_published_from_its_release_and_pointed_at_the_customers_connection()
    {
        var facts = Facts.Build(Twelve, releases: Facts.Released(Facts.Statement));
        var customer = facts.Customers[2];
        var lacking = With(
            facts with { Items = [.. facts.Items.Where(x => !(x.WorkspaceId == Workspace("Customer03") && x.Kind != CatalogKind.SemanticModel))] },
            Found(FindingRules.MissingStandard, "customer", customer.Id, customer.Id));

        var draft = RepairPlanner.Plan(lacking, new RepairRequest([FindingRules.MissingStandard], customer.Id)).Draft!;

        draft.Title.ShouldBe("Repair Customer03");
        var operations = draft.Steps.Select(x => x.Operation).ToList();
        // The statement has a release; the dashboard does not, and that is said.
        operations.Select(x => x.Action).ShouldBe(["publish-item", "bind-to-connection"]);
        var publish = (PublishItem)operations[0];
        (publish.ItemName, publish.WorkspaceName, publish.Replaces).ShouldBe(("Standard-Statement", "ACME-PROD-Customer03", false));
        ((BindToConnection)operations[1]).ConnectionName.ShouldBe("ACME-PROD-Customer03-Reports");
        draft.Notes[0].ShouldBe("1 missing report has no release uploaded and is not published: Sales-Analysis.");

        RepairPlanner.Plan(lacking with { Releases = new Dictionary<CatalogKey, PlanRelease>() }, new RepairRequest(null, null))
            .Errors["rules"][0].ShouldStartWith("Nothing can be repaired yet: the missing reports have no release uploaded");
    }

    [Fact]
    public void Missing_access_is_given_and_extra_access_is_never_taken_away()
    {
        var facts = Facts.Build(Twelve);
        var customer = facts.Customers[4];
        var workspace = Workspace("Customer05");
        var guest = new Grant("user-guest", "Guest Analyst", PrincipalKind.User, "Viewer");
        var odd = With(
            facts with { Access = new Dictionary<Guid, IReadOnlyList<Grant>>(facts.Access) { [workspace] = [Facts.Service, guest] } },
            Found(FindingRules.AccessDiffers, "workspace", workspace, customer.Id));

        var draft = RepairPlanner.Plan(odd, new RepairRequest(null, null)).Draft!;

        draft.Steps.ShouldHaveSingleItem().Operation.ShouldBe(
            new GrantAccess(ItemRef.Existing(workspace), "ACME-PROD-Customer05", Facts.Admins.PrincipalId, "Reporting Admins", PrincipalKind.Group, "Admin"));
        draft.Notes[0].ShouldStartWith("1 workspace has access the rest of the fleet lacks. A repair gives what is missing and never takes access away");
        draft.Steps.ShouldAllBe(x => !x.Operation.Destructive);
    }

    [Fact]
    public void A_customer_without_connections_gets_them_only_when_where_they_point_can_be_worked_out()
    {
        var facts = Facts.Build(Twelve);
        var customer = facts.Customers[6];
        var without = With(
            facts with { Connections = [.. facts.Connections.Where(x => !x.CustomerIds.Contains(customer.Id))] },
            Found(FindingRules.NoConnection, "customer", customer.Id, customer.Id));

        var draft = RepairPlanner.Plan(without, new RepairRequest(null, null)).Draft!;

        draft.Steps.Select(x => x.Operation).OfType<CreateConnection>().Select(x => (x.ConnectionName, x.Path)).ShouldBe(
        [
            ("ACME-PROD-Customer07-Warehouse", "db.internal;customer07_prod"),
            ("ACME-PROD-Customer07-Reports", "driver={x};server=db.internal;database=customer07_prod"),
        ]);

        // When every customer's database has a name of its own, a repair has nobody to ask and creates nothing.
        var opaque = without with { Connections = [.. without.Connections.Select((x, i) => x with { Path = $"db.internal;tenant_{i:x8}" })] };
        RepairPlanner.Plan(opaque, new RepairRequest(null, null)).Errors["rules"]
            .ShouldBe(["Nothing can be repaired: where the missing connections point differs for every customer and is not known."]);
    }

    [Fact]
    public void A_model_reading_from_a_source_that_has_gone_is_pointed_at_its_customers_connection()
    {
        var facts = Facts.Build(Twelve);
        var customer = facts.Customers[8];
        var gone = Guid.NewGuid();
        var broken = With(
            facts with { ModelSources = [.. facts.ModelSources.Where(x => x.ModelId != Model("Customer09")), new PlanModelSource(Model("Customer09"), gone)] },
            Found(FindingRules.UnseenDataSource, "data-source", gone, customer.Id));

        var draft = RepairPlanner.Plan(broken, new RepairRequest(null, null)).Draft!;

        draft.Steps.ShouldHaveSingleItem().Operation.ShouldBe(new BindToConnection(
            ItemRef.Existing(Workspace("Customer09")), "ACME-PROD-Customer09", Model("Customer09"), "Sales-Analysis", CatalogKind.SemanticModel,
            ItemRef.Existing(Facts.Id("ACME-PROD-Customer09:pg")), "ACME-PROD-Customer09-Warehouse", Facts.Gateway.Id));
    }

    [Fact]
    public void Only_the_kinds_asked_for_and_only_what_a_change_can_fix_are_acted_on()
    {
        var facts = Facts.Build(Twelve);
        var (a, b) = (facts.Customers[0], facts.Customers[1]);
        var found = With(facts,
            Found(FindingRules.RefreshFailed, "model", Model("Customer01"), a.Id),
            Found(FindingRules.ScheduleOff, "model", Model("Customer02"), b.Id),
            Found(FindingRules.NoReports, "customer", b.Id, b.Id));

        RepairPlanner.Plan(found, new RepairRequest([FindingRules.ScheduleOff], null)).Draft!.Steps.ShouldHaveSingleItem().Operation.ShouldBeOfType<EnableRefreshSchedule>();
        RepairPlanner.Plan(found, new RepairRequest(null, a.Id)).Draft!.Steps.ShouldHaveSingleItem().Operation.ShouldBeOfType<RefreshModel>();

        RepairPlanner.Plan(found, new RepairRequest([FindingRules.NoReports], null)).Errors["rules"].ShouldBe(["\"No reports\" cannot be repaired by a plan. It needs a person."]);
        RepairPlanner.Plan(found, new RepairRequest(["made-up"], null)).Errors["rules"].ShouldBe(["That is not a kind of finding."]);
        RepairPlanner.Plan(found, new RepairRequest(null, Guid.NewGuid())).Errors["customerId"].ShouldBe(["No such customer."]);
        RepairPlanner.Plan(facts, new RepairRequest(null, null)).Errors["rules"].ShouldBe(["There is no open finding of that kind to repair."]);
        RepairPlanner.Repairable.ShouldAllBe(x => FindingRules.Titles.ContainsKey(x));
    }

    /* ------------------------------- Rebind ------------------------------- */

    [Fact]
    public void A_fleet_whose_models_all_read_from_their_own_connection_needs_no_rebind()
    {
        RebindPlanner.Plan(Facts.Build(Twelve), new RebindRequest(null, null)).Errors["customerId"]
            .ShouldBe(["Every semantic model already reads from one of its own customer's connections."]);
        RebindPlanner.Plan(Facts.Build(Twelve), new RebindRequest(Guid.NewGuid(), null)).Errors["customerId"].ShouldBe(["No such customer."]);
    }

    [Fact]
    public void A_model_reading_from_someone_elses_connection_or_from_one_that_is_gone_is_pointed_at_its_own()
    {
        var facts = Facts.Build(Twelve);
        var wrong = facts with
        {
            ModelSources =
            [
                .. facts.ModelSources.Where(x => x.ModelId != Model("Customer02") && x.ModelId != Model("Customer05")),
                new PlanModelSource(Model("Customer02"), Facts.Id("ACME-PROD-Customer03:pg")),
                new PlanModelSource(Model("Customer05"), Guid.NewGuid()),
            ],
        };

        var draft = RebindPlanner.Plan(wrong, new RebindRequest(null, null)).Draft!;

        draft.Title.ShouldBe("Point 2 items of the fleet at the right connection");
        draft.Steps.Select(x => (x.CustomerName, ((BindToConnection)x.Operation).ConnectionName, x.Wave)).ShouldBe(
        [
            ("Customer02", "ACME-PROD-Customer02-Warehouse", 1),
            ("Customer05", "ACME-PROD-Customer05-Warehouse", 2),
        ]);
        draft.Notes.ShouldBe(["10 semantic models already read from a connection of their own customer and are left alone."]);

        RebindPlanner.Plan(wrong, new RebindRequest(wrong.Customers[1].Id, null)).Draft!.Title.ShouldBe("Point 1 item of Customer02 at the right connection");
    }

    [Fact]
    public void Paginated_reports_are_only_pointed_anywhere_when_asked_and_then_all_of_them_are()
    {
        var facts = Facts.Build(Twelve);
        var customer = facts.Customers[0];

        var draft = RebindPlanner.Plan(facts, new RebindRequest(customer.Id, true)).Draft!;

        draft.Steps.ShouldHaveSingleItem().Operation.ShouldBe(new BindToConnection(
            ItemRef.Existing(Workspace("Customer01")), "ACME-PROD-Customer01", Facts.Id("ACME-PROD-Customer01:statement"), "Standard-Statement",
            CatalogKind.PaginatedReport, ItemRef.Existing(Facts.Id("ACME-PROD-Customer01:odbc")), "ACME-PROD-Customer01-Reports", Facts.Gateway.Id));
        draft.Notes.Last().ShouldStartWith("Paginated reports are all pointed at their customer's connection");
    }

    [Fact]
    public void Which_connection_each_kind_reads_through_is_worked_out_until_the_operator_rules()
    {
        var facts = Facts.Build(Twelve);
        var templates = ConnectionTemplates.Infer(facts);

        var inferred = BindingChoice.Resolve(templates, null);
        (inferred.Models!.NamePattern, inferred.Paginated!.NamePattern, inferred.ModelsDecided, inferred.PaginatedDecided)
            .ShouldBe(("-Warehouse", "-Reports", false, false));

        // With a third kind of connection there is no telling which one paginated reports use.
        var third = facts with
        {
            Connections = [.. facts.Connections, .. facts.Customers.Select(c => new PlanConnection(
                Guid.NewGuid(), $"ACME-PROD-{c.Name}-Archive", "Odbc", Facts.Gateway.Id, "x", "Basic", [c.Id], "-Archive"))],
        };
        var three = ConnectionTemplates.Infer(third);
        BindingChoice.Resolve(three, null).Paginated.ShouldBeNull();

        // The operator's ruling settles it, in any spelling, and a ruling that names nothing the fleet has is ignored.
        var ruled = BindingChoice.Resolve(three, new BindingRule(null, "-archive"));
        (ruled.Paginated!.NamePattern, ruled.PaginatedDecided, ruled.ModelsDecided).ShouldBe(("-Archive", true, false));
        BindingChoice.Resolve(three, new BindingRule("-Nope", null)).Models!.NamePattern.ShouldBe("-Warehouse");

        // A ruling on models moves them, even off the connection they use today.
        var moved = RebindPlanner.Plan(third with { Binding = new BindingRule("-Archive", null), ModelSources = [new PlanModelSource(Model("Customer01"), Guid.NewGuid())] },
            new RebindRequest(third.Customers[0].Id, null)).Draft!;
        ((BindToConnection)moved.Steps.Single().Operation).ConnectionName.ShouldBe("ACME-PROD-Customer01-Archive");
    }
}
