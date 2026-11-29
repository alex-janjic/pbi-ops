using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Customers;

namespace PbiOps.Tests.Changes;

public sealed class PlannerTests
{
    private static readonly string[] Twelve = [.. Enumerable.Range(1, 12).Select(i => $"Customer{i:00}")];

    private static OnboardRequest Onboard(string? name = "Newco", Guid? capacityId = null, string? prefix = null,
        IReadOnlyDictionary<string, string>? paths = null) => new(name, capacityId, prefix, paths);

    [Fact]
    public void Connections_are_made_the_way_most_customers_have_them()
    {
        var templates = ConnectionTemplates.Infer(Facts.Build(Twelve));

        templates.Select(x => (x.NamePattern, x.Type, x.Customers)).ShouldBe([("-Warehouse", "PostgreSql", 12), ("-Reports", "Odbc", 12)]);
        // Semantic models read through the first; the customer's name is found in the path and taken out.
        (templates[0].ModelsUse, templates[1].ModelsUse).ShouldBe((12, 0));
        templates[0].PathTemplate.ShouldBe("db.internal;{customer:lower}_prod");
        templates[0].PathFor("Newco").ShouldBe("db.internal;newco_prod");
        templates[1].PathFor("Newco").ShouldBe("driver={x};server=db.internal;database=newco_prod");
        templates.ShouldAllBe(x => x.GatewayId == Facts.Gateway.Id && x.CredentialType == "Basic");
    }

    [Fact]
    public void Where_paths_differ_per_customer_the_shared_parts_are_kept_and_the_rest_is_a_blank_to_fill_in()
    {
        // Each customer's database has a name of its own that cannot be worked out from the customer's name.
        var facts = Facts.Build(Twelve);
        var opaque = facts with
        {
            Connections = [.. facts.Connections.Select((x, i) => x with
            {
                Path = x.Type == "Odbc"
                    ? $"driver={{x}};server=db.internal;port=5432;database=tenant_{i:x8};sslmode=require"
                    : $"db.internal;tenant_{i:x8}",
            })],
        };

        var templates = ConnectionTemplates.Infer(opaque);

        templates.Single(x => x.Type == "PostgreSql").PathTemplate.ShouldBe("db.internal;<database>");
        templates.Single(x => x.Type == "Odbc").PathTemplate.ShouldBe("driver={x};server=db.internal;port=5432;database=<database>;sslmode=require");
        ConnectionTemplates.Blanks("db.internal;<database>").ShouldBe(["<database>"]);
        // A driver name in braces is not a blank.
        ConnectionTemplates.Blanks("driver={ODBC Driver 18 for SQL Server};server=db.internal;database=alder").ShouldBeEmpty();

        var draft = OnboardingPlanner.Plan(opaque, Onboard(paths: new Dictionary<string, string> { ["-Warehouse"] = "db.internal;tenant_new" })).Draft!;
        draft.Steps.Select(x => x.Operation).OfType<CreateConnection>().Select(x => x.Path)
            .ShouldBe(["db.internal;tenant_new", "driver={x};server=db.internal;port=5432;database=<database>;sslmode=require"]);
        draft.Notes.ShouldContain(
            "Where 1 connection points is not complete, because part of it differs for every customer: ACME-PROD-Newco-Reports. "
            + "Write the plan again with it filled in before applying.");
    }

    [Fact]
    public void A_way_of_naming_that_few_customers_use_is_not_copied()
    {
        var facts = Facts.Build(Twelve);
        var odd = facts.Customers[0];
        var withLegacy = facts with
        {
            Connections = [.. facts.Connections, new PlanConnection(Guid.NewGuid(), "ACME-PROD-Customer01-Backup", "Odbc", Facts.Gateway.Id, "x", "Basic", [odd.Id], "-Backup")],
        };

        ConnectionTemplates.Infer(withLegacy).Select(x => x.NamePattern).ShouldNotContain("-Backup");
        ConnectionTemplates.Infer(Facts.Build([])).ShouldBeEmpty();
    }

    [Fact]
    public void Onboarding_sets_a_customer_up_like_the_rest_of_the_fleet()
    {
        var facts = Facts.Build(Twelve, releases: Facts.Released(Facts.Dashboard, Facts.Statement));

        var draft = OnboardingPlanner.Plan(facts, Onboard()).Draft!;

        draft.Title.ShouldBe("Onboard Newco");
        draft.Steps.ShouldAllBe(x => x.CustomerName == "Newco" && x.CustomerId == null && x.Wave == 1);
        draft.Steps.Select(x => x.Operation.Action).ShouldBe(
        [
            "create-workspace",
            "grant-access", "grant-access",
            "create-connection", "create-connection",
            "publish-item", "bind-to-connection", "publish-item", "bind-to-connection",
        ]);

        var operations = draft.Steps.Select(x => x.Operation).ToList();
        operations.OfType<CreateWorkspace>().Select(x => (x.WorkspaceName, x.CapacityId)).ShouldBe(
            [("ACME-PROD-Newco", Facts.Capacity.Id)]);
        // The workspace gets the usual grants, and each refers to the step that creates it, not to an ID that does not exist yet.
        operations.OfType<GrantAccess>().Select(x => (x.Workspace.Step, x.DisplayName)).ShouldBe(
            [(1, "Reporting Admins"), (1, "Fleet Service")]);
        operations.OfType<CreateConnection>().Select(x => (x.ConnectionName, x.Path, x.GatewayName)).ShouldBe(
        [
            ("ACME-PROD-Newco-Warehouse", "db.internal;newco_prod", "test-gateway"),
            ("ACME-PROD-Newco-Reports", "driver={x};server=db.internal;database=newco_prod", "test-gateway"),
        ]);

        // The interactive report's model reads through the connection the fleet's models use; the paginated report gets the other one.
        operations.OfType<BindToConnection>().Select(x => (x.ItemName, x.Kind, x.Connection.Step, x.ConnectionName)).ShouldBe(
        [
            ("Standard-Statement", CatalogKind.PaginatedReport, 5, "ACME-PROD-Newco-Reports"),
            ("Sales-Analysis", CatalogKind.SemanticModel, 4, "ACME-PROD-Newco-Warehouse"),
        ]);
        // The gateway travels with the step, because Power BI asks for it when pointing an item at a connection.
        operations.OfType<BindToConnection>().ShouldAllBe(x => x.GatewayId == Facts.Gateway.Id);
        operations.OfType<PublishItem>().ShouldAllBe(x => x.Workspace.Step == 1 && !x.Replaces && x.Version == "1.0");
        draft.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void A_standard_report_without_a_release_is_left_out_and_said_so()
    {
        var draft = OnboardingPlanner.Plan(Facts.Build(Twelve, releases: Facts.Released(Facts.Statement)), Onboard()).Draft!;

        draft.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.ItemName).ShouldBe(["Standard-Statement"]);
        draft.Notes.ShouldHaveSingleItem().ShouldBe(
            "1 standard report has no release uploaded and is not part of this plan: Sales-Analysis. Upload a release in the catalog to include it.");
    }

    [Fact]
    public void A_path_set_by_hand_wins_over_the_one_worked_out()
    {
        var draft = OnboardingPlanner.Plan(Facts.Build(Twelve), Onboard(paths: new Dictionary<string, string> { ["-warehouse"] = " other.internal;newco " })).Draft!;

        draft.Steps.Select(x => x.Operation).OfType<CreateConnection>().Select(x => x.Path)
            .ShouldBe(["other.internal;newco", "driver={x};server=db.internal;database=newco_prod"]);
    }

    [Fact]
    public void An_empty_fleet_still_gets_a_workspace_and_says_what_it_could_not_work_out()
    {
        var draft = OnboardingPlanner.Plan(Facts.Build([]), Onboard()).Draft!;

        draft.Steps.Select(x => x.Operation.Action).ShouldBe(["create-workspace"]);
        draft.Notes.Count.ShouldBe(2);
        draft.Notes.ShouldContain(x => x.StartsWith("No access is added"));
        draft.Notes.ShouldContain(x => x.StartsWith("No connection is created"));
    }

    [Fact]
    public void A_first_customer_is_made_from_what_the_operator_states()
    {
        // No customer, no workspace, no connection: only a rule written by hand, a capacity, and one report ruled standard with a release.
        var statement = new CatalogKey("Monthly-Statement", CatalogKind.PaginatedReport);
        var facts = Facts.Build([], rule: new NamingRule([new NamingPrefix("NORTH-", null)])) with
        {
            Standard = [statement],
            Releases = Facts.Released(statement),
        };
        var group = "11111111-2222-4333-8444-555555555555";

        var draft = OnboardingPlanner.Plan(facts, Onboard("Contoso") with
        {
            AddAccess = [new NewGrant(" ada@contoso.example "), new NewGrant(group, PbiOps.Core.Fleet.PrincipalKind.Group, "viewer")],
        }).Draft!;

        draft.Steps[0].Operation.Describe().ShouldBe("Create workspace NORTH-Contoso on capacity test-capacity.");
        // Whoever was named gets the role on the workspace the plan creates; a user is an admin unless said otherwise.
        draft.Steps.Select(x => x.Operation).OfType<GrantAccess>().Select(x => (x.WorkspaceName, x.PrincipalId, x.Kind, x.Role)).ShouldBe([
            ("NORTH-Contoso", "ada@contoso.example", PbiOps.Core.Fleet.PrincipalKind.User, "Admin"),
            ("NORTH-Contoso", group, PbiOps.Core.Fleet.PrincipalKind.Group, "Viewer")]);
        draft.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldHaveSingleItem()
            .ShouldSatisfyAllConditions(x => x.ItemName.ShouldBe("Monthly-Statement"), x => x.WorkspaceName.ShouldBe("NORTH-Contoso"), x => x.Replaces.ShouldBeFalse());
        draft.Steps.ShouldAllBe(x => !x.Operation.UsesGateway && x.Operation.ExistingWorkspaces.Count == 0);

        // What is not done while nothing says how is said once, with what it means and what to do about it.
        draft.Notes.ShouldHaveSingleItem().ShouldBe(
            "No connection is created: there is no customer yet to learn from how connections are made, and none was written down. "
            + "Reports are published without being pointed at one, so those that read a database show no data. "
            + "To have connections made with every customer, say how on the Connections screen and write this plan again.");

        // With nobody named, it says who alone can open the workspace.
        OnboardingPlanner.Plan(facts, Onboard("Contoso")).Draft!.Notes.ShouldContain(
            "No access is added: there is no workspace yet to learn from who usually has access, and nobody was named. "
            + "Only the identity PBI-Ops connects with can open the new workspace.");
    }

    [Fact]
    public void Someone_named_by_hand_is_added_to_the_usual_grants_and_wins_over_one_of_them()
    {
        var facts = Facts.Build(Twelve);

        var draft = OnboardingPlanner.Plan(facts, Onboard() with
        {
            WithConnections = false,
            AddAccess = [new NewGrant("lin@newco.example", null, "Member"), new NewGrant(Facts.Admins.PrincipalId, PbiOps.Core.Fleet.PrincipalKind.User, "Viewer")],
        });

        // The usual group is named by something that is not an ID or an address here, so it is refused rather than guessed at.
        draft.Draft.ShouldBeNull();
        draft.Errors["addAccess"].ShouldBe(["\"group-admins\" is not an email address. Give the address the user signs in with."]);

        var twice = OnboardingPlanner.Plan(facts, Onboard() with { AddAccess = [new NewGrant("lin@newco.example"), new NewGrant("LIN@newco.example")] });
        twice.Errors["addAccess"].ShouldBe(["\"LIN@newco.example\" is named twice."]);

        var added = OnboardingPlanner.Plan(facts, Onboard() with { WithConnections = false, AddAccess = [new NewGrant("lin@newco.example", null, "Member")] }).Draft!;
        added.Steps.Select(x => x.Operation).OfType<GrantAccess>().Select(x => (x.PrincipalId, x.Role)).ShouldBe([
            (Facts.Admins.PrincipalId, "Admin"), (Facts.Service.PrincipalId, "Admin"), ("lin@newco.example", "Member")]);
        added.Notes.ShouldNotContain(x => x.Contains("usual grants"));
    }

    [Theory]
    [InlineData(null, "name", "Give the customer a name.")]
    [InlineData("  ", "name", "Give the customer a name.")]
    [InlineData("customer01", "name", "A customer of that name exists already.")]
    public void Onboarding_refuses_a_name_that_would_not_work(string? name, string field, string message)
    {
        var result = OnboardingPlanner.Plan(Facts.Build(Twelve), Onboard(name));

        result.Draft.ShouldBeNull();
        result.Errors[field].ShouldBe([message]);
    }

    [Fact]
    public void Onboarding_refuses_what_is_outside_the_rule_or_the_scope()
    {
        var facts = Facts.Build(Twelve);

        OnboardingPlanner.Plan(facts, Onboard(capacityId: Guid.NewGuid())).Errors.Keys.ShouldBe(["capacityId"]);
        OnboardingPlanner.Plan(facts, Onboard(prefix: "OTHER-")).Errors.Keys.ShouldBe(["prefix"]);
        OnboardingPlanner.Plan(facts, Onboard(new string('x', 101))).Errors["name"].ShouldBe(["Use at most 100 characters."]);
        OnboardingPlanner.Plan(Facts.Build(Twelve, useRule: false), Onboard()).Errors["name"][0].ShouldStartWith("Confirm how workspace names map to customers first.");

        // With two starts in the rule, one must be chosen; the one chosen is used as written in the rule.
        var two = Facts.Build(Twelve, rule: new NamingRule([new NamingPrefix("ACME-PROD-", "PROD"), new NamingPrefix("ACME-UAT-", "UAT")]));
        OnboardingPlanner.Plan(two, Onboard()).Errors.Keys.ShouldBe(["prefix"]);
        OnboardingPlanner.Plan(two, Onboard(prefix: "acme-uat-")).Draft!.Steps[0].Operation.ShouldBe(new CreateWorkspace("ACME-UAT-Newco", Facts.Capacity.Id, "test-capacity"));
    }

    [Fact]
    public void Offboarding_removes_the_workspaces_and_only_the_connections_that_are_the_customers_alone()
    {
        var facts = Facts.Build(Twelve);
        var customer = facts.Customers[3];
        var other = facts.Customers[4];
        var shared = new PlanConnection(Guid.NewGuid(), "ACME-PROD-Shared-Warehouse", "Sql", Facts.Gateway.Id, "wh", "Basic", [customer.Id, other.Id], null);

        var draft = OffboardingPlanner.Plan(facts with { Connections = [.. facts.Connections, shared] }, customer.Id).Draft!;

        draft.Title.ShouldBe("Offboard Customer04");
        draft.Steps.ShouldAllBe(x => x.CustomerId == customer.Id && x.CustomerName == "Customer04" && x.Operation.Destructive);
        draft.Steps.Select(x => x.Operation).ShouldBe(
        [
            new DeleteWorkspace(ItemRef.Existing(Facts.Id("workspace:ACME-PROD-Customer04")), "ACME-PROD-Customer04", 2, 1),
            new DeleteConnection(Facts.Id("ACME-PROD-Customer04:odbc"), Facts.Gateway.Id, "ACME-PROD-Customer04-Reports"),
            new DeleteConnection(Facts.Id("ACME-PROD-Customer04:pg"), Facts.Gateway.Id, "ACME-PROD-Customer04-Warehouse"),
        ]);
        draft.Notes[0].ShouldBe("1 connection is shared with other customers and left alone: ACME-PROD-Shared-Warehouse.");
        draft.Steps[0].Operation.Describe().ShouldBe("Delete workspace ACME-PROD-Customer04 with its 2 reports and 1 semantic model.");
    }

    [Fact]
    public void Offboarding_someone_who_is_not_a_customer_writes_no_plan()
    {
        OffboardingPlanner.Plan(Facts.Build(Twelve), Guid.NewGuid()).Errors["customerId"].ShouldBe(["No such customer."]);
        OffboardingPlanner.Plan(Facts.Build(Twelve), null).Draft.ShouldBeNull();
    }

    [Fact]
    public void Onboarding_can_leave_out_the_connections_and_the_access()
    {
        var facts = Facts.Build(Twelve, releases: new Dictionary<CatalogKey, PlanRelease>
        {
            [Facts.Statement] = new(Guid.NewGuid(), Facts.Statement, "2.0"),
        });

        var draft = OnboardingPlanner.Plan(facts, Onboard() with { WithConnections = false, Access = [] }).Draft!;

        // A workspace and the one report that has a release. Nothing on the gateway, nobody given access.
        draft.Steps.Select(x => x.Operation.Action).ShouldBe(["create-workspace", "publish-item"]);
        draft.Steps.ShouldAllBe(x => !x.Operation.UsesGateway && x.Operation.ExistingWorkspaces.Count == 0);
        draft.Notes.ShouldContain("No access is added, as asked. Whoever applies the plan is the only one who can open the new workspace.");
        draft.Notes.ShouldContain(x => x.StartsWith("No connection is created, as asked."));
        draft.Notes.ShouldNotContain(x => x.Contains("could not be told which connection"));

        // Some of the usual grants, by principal.
        var some = OnboardingPlanner.Plan(facts, Onboard() with { WithConnections = false, Access = [Facts.Admins.PrincipalId] }).Draft!;
        some.Steps.Select(x => x.Operation).OfType<GrantAccess>().ShouldHaveSingleItem().PrincipalId.ShouldBe(Facts.Admins.PrincipalId);
        some.Notes.ShouldContain("1 of the usual grants is left out, as asked.");

        // Only what the fleet already grants can be chosen: this is not a way to give access to anyone at all.
        OnboardingPlanner.Plan(facts, Onboard() with { Access = ["someone-else"] }).Errors["access"].ShouldBe(["Choose only from the grants most workspaces share."]);
    }

    [Fact]
    public void An_operation_says_which_existing_workspaces_it_acts_in_and_whether_it_needs_the_gateway()
    {
        var existing = Guid.NewGuid();
        var here = ItemRef.Existing(existing);
        var made = ItemRef.CreatedBy(1);

        // A workspace an earlier step creates does not exist yet, so it is not among the existing ones.
        new CreateWorkspace("W", Guid.NewGuid(), "c").ExistingWorkspaces.ShouldBeEmpty();
        new PublishItem(made, "W", "R", CatalogKind.PaginatedReport, Guid.NewGuid(), "1", false).ExistingWorkspaces.ShouldBeEmpty();
        new GrantAccess(made, "W", "p", "P", PbiOps.Core.Fleet.PrincipalKind.Group, "Admin").ExistingWorkspaces.ShouldBeEmpty();

        FleetOperation[] inExisting =
        [
            new DeleteWorkspace(here, "W", 0, 0),
            new GrantAccess(here, "W", "p", "P", PbiOps.Core.Fleet.PrincipalKind.Group, "Admin"),
            new RevokeAccess(here, "W", "p", "P"),
            new PublishItem(here, "W", "R", CatalogKind.PaginatedReport, Guid.NewGuid(), "1", true),
            new DeleteItem(existing, "W", Guid.NewGuid(), "R", CatalogKind.PaginatedReport),
            new BindToConnection(here, "W", null, "R", CatalogKind.SemanticModel, ItemRef.Existing(Guid.NewGuid()), "C"),
            new RefreshModel(existing, "W", Guid.NewGuid(), "M"),
            new EnableRefreshSchedule(existing, "W", Guid.NewGuid(), "M"),
        ];
        inExisting.ShouldAllBe(x => x.ExistingWorkspaces.SequenceEqual(new[] { existing }) && x.InWorkspace == "W");

        FleetOperation[] onGateway =
        [
            new CreateConnection("C", "PostgreSql", Guid.NewGuid(), "g", "path", "Basic"),
            new DeleteConnection(Guid.NewGuid(), Guid.NewGuid(), "C"),
            new BindToConnection(here, "W", null, "R", CatalogKind.SemanticModel, ItemRef.Existing(Guid.NewGuid()), "C"),
        ];
        onGateway.ShouldAllBe(x => x.UsesGateway);
        inExisting.Where(x => x is not BindToConnection).ShouldAllBe(x => !x.UsesGateway);

        // None of this is written into a stored plan: it is worked out from what is.
        OperationJson.Write(new DeleteWorkspace(here, "W", 0, 0)).ShouldNotContain("existingWorkspaces");
        OperationJson.Write(new CreateConnection("C", "PostgreSql", null, null, null, null)).ShouldNotContain("usesGateway");
    }
}
