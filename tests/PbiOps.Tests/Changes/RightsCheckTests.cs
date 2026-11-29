using PbiOps.Core.Access;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.PowerBi;

namespace PbiOps.Tests.Changes;

/// <summary>
/// The rights check says "missing" only for what was read, and "unknown" for
/// everything that cannot be told from outside. These tests are that promise,
/// rule by rule.
/// </summary>
public sealed class RightsCheckTests
{
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid Gateway = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    private static readonly Guid Alder = Guid.Parse("b0000000-0000-4000-8000-000000000001");
    private static readonly Guid Birch = Guid.Parse("b0000000-0000-4000-8000-000000000002");
    private static readonly Guid ObjectId = Guid.Parse("e0000000-0000-4000-8000-000000000001");
    private static readonly Guid ClientId = Guid.Parse("e0000000-0000-4000-8000-000000000002");

    private static readonly RightsIdentity Person = new(ConnectionKind.AzureCli, "ada@example.test", null, null);
    private static readonly RightsIdentity Principal = new(ConnectionKind.ServicePrincipal, null, ObjectId.ToString(), ClientId.ToString());

    private static RightsFacts Facts(
        RightsIdentity? identity = null,
        Dictionary<Guid, CapacityRight?>? capacities = null,
        Dictionary<Guid, IReadOnlyList<Grant>>? access = null,
        Dictionary<Guid, RightAnswer>? gateways = null,
        bool noCapacities = false) => new(
        identity ?? Person,
        noCapacities ? null : capacities ?? [],
        access ?? [],
        gateways ?? [],
        new Dictionary<Guid, string> { [Gateway] = "main-gateway" });

    private static PublishItem Publish(Guid workspace, string name) =>
        new(ItemRef.Existing(workspace), name, "Statement", CatalogKind.PaginatedReport, Guid.NewGuid(), "2", Replaces: true);

    private static Dictionary<Guid, IReadOnlyList<Grant>> Listed(Guid workspace, string principal, string role, PrincipalKind kind = PrincipalKind.User) =>
        new() { [workspace] = [new Grant("someone.else@example.test", "Someone Else", PrincipalKind.User, "Admin"), new Grant(principal, principal, kind, role)] };

    [Theory]
    [InlineData(CapacityRight.Admin, RightStatus.Ok, "It has admin rights on this capacity.")]
    [InlineData(CapacityRight.Assign, RightStatus.Ok, "It has assign permissions on this capacity.")]
    [InlineData(CapacityRight.None, RightStatus.Missing, "It can see this capacity and has no rights on it. Putting a workspace on a capacity needs admin rights or assign permissions on it.")]
    [InlineData(null, RightStatus.Unknown, "Power BI did not say which rights it has on this capacity. Putting a workspace on a capacity needs admin rights or assign permissions on it.")]
    public void Putting_a_workspace_on_a_capacity_is_judged_by_the_right_power_bi_reports(CapacityRight? right, RightStatus status, string detail)
    {
        FleetOperation[] plan = [new CreateWorkspace("ACME-PROD-Newco", Capacity, "main"), new CreateWorkspace("ACME-PROD-Newco-Custom", Capacity, "main")];

        var checks = RightsChecker.Check(plan, Facts(capacities: new() { [Capacity] = right }));

        checks.Single(x => x.Subject == "Capacity main").ShouldBe(new RightCheck("Capacity main", "Put 2 workspaces on it", status, detail));
    }

    [Fact]
    public void A_capacity_power_bi_does_not_list_is_missing_and_one_that_could_not_be_read_is_unknown()
    {
        FleetOperation[] plan = [new CreateWorkspace("ACME-PROD-Newco", Capacity, "main")];

        var unlisted = RightsChecker.Check(plan, Facts(capacities: new() { [Guid.NewGuid()] = CapacityRight.Admin })).Single(x => x.Subject == "Capacity main");
        (unlisted.What, unlisted.Status).ShouldBe(("Put 1 workspace on it", RightStatus.Missing));
        unlisted.Detail.ShouldStartWith("Power BI does not list this capacity for ada@example.test.");

        var unread = RightsChecker.Check(plan, Facts(noCapacities: true)).Single(x => x.Subject == "Capacity main");
        (unread.Status, unread.Detail).ShouldBe((RightStatus.Unknown, "The capacities could not be read just now, so this could not be checked."));
    }

    [Fact]
    public void Whether_workspaces_may_be_created_at_all_is_never_claimed_to_be_known()
    {
        FleetOperation[] plan = [new CreateWorkspace("ACME-PROD-Newco", Capacity, "main")];
        var admin = new Dictionary<Guid, CapacityRight?> { [Capacity] = CapacityRight.Admin };

        var person = RightsChecker.Check(plan, Facts(Person, admin));
        // Worst first: the one thing that cannot be read comes before the one that is fine.
        person.Select(x => (x.Subject, x.Status)).ShouldBe([("The tenant", RightStatus.Unknown), ("Capacity main", RightStatus.Ok)]);
        person[0].What.ShouldBe("Create 1 workspace");
        person[0].Detail.ShouldStartWith("Whether this account may create workspaces is a tenant setting, which cannot be read from outside.");

        var principal = RightsChecker.Check(plan, Facts(Principal, admin))[0];
        principal.Detail.ShouldContain("\"Service principals can create workspaces, connections, and deployment pipelines\" must be on for it.");

        // A plan that creates no workspace says nothing about creating them.
        RightsChecker.Check([Publish(Alder, "ACME-PROD-Alder")], Facts()).ShouldNotContain(x => x.Subject == "The tenant");
    }

    [Theory]
    [InlineData("Admin", RightStatus.Ok)]
    [InlineData("Member", RightStatus.Ok)]
    [InlineData("Contributor", RightStatus.Ok)]
    [InlineData("Viewer", RightStatus.Missing)]
    public void Publishing_to_a_workspace_that_exists_needs_contributor_or_more(string role, RightStatus status)
    {
        var check = RightsChecker.Check([Publish(Alder, "ACME-PROD-Alder")], Facts(access: Listed(Alder, "Ada@Example.test", role))).ShouldHaveSingleItem();

        (check.Subject, check.What, check.Status).ShouldBe(("Workspace ACME-PROD-Alder", "Publish, delete or refresh content", status));
        check.Detail.ShouldStartWith($"As of the last import it is listed as {role}.");
    }

    [Theory]
    [InlineData("Admin", RightStatus.Ok, RightStatus.Ok, RightStatus.Ok)]
    [InlineData("Member", RightStatus.Missing, RightStatus.Unknown, RightStatus.Unknown)]
    [InlineData("Contributor", RightStatus.Missing, RightStatus.Missing, RightStatus.Unknown)]
    [InlineData("Viewer", RightStatus.Missing, RightStatus.Missing, RightStatus.Missing)]
    public void Deleting_changing_access_and_taking_items_over_ask_for_more_and_only_admin_is_certain(
        string role, RightStatus delete, RightStatus access, RightStatus takeOver)
    {
        var facts = Facts(access: Listed(Alder, "ada@example.test", role));
        RightStatus For(FleetOperation operation) => RightsChecker.Check([operation], facts).Single(x => x.Subject.StartsWith("Workspace")).Status;

        For(new DeleteWorkspace(ItemRef.Existing(Alder), "ACME-PROD-Alder", 1, 0)).ShouldBe(delete);
        For(new GrantAccess(ItemRef.Existing(Alder), "ACME-PROD-Alder", "bo@example.test", "Bo", PrincipalKind.User, "Viewer")).ShouldBe(access);
        For(new RevokeAccess(ItemRef.Existing(Alder), "ACME-PROD-Alder", "bo@example.test", "Bo")).ShouldBe(access);
        For(new EnableRefreshSchedule(Alder, "ACME-PROD-Alder", Guid.NewGuid(), "Sales")).ShouldBe(takeOver);
        For(new RefreshModel(Alder, "ACME-PROD-Alder", Guid.NewGuid(), "Sales")).ShouldBe(role == "Viewer" ? RightStatus.Missing : RightStatus.Ok);
    }

    [Fact]
    public void An_identity_that_is_not_listed_itself_is_unknown_never_missing()
    {
        var plan = new FleetOperation[] { Publish(Alder, "ACME-PROD-Alder"), new DeleteWorkspace(ItemRef.Existing(Alder), "ACME-PROD-Alder", 1, 0) };

        // Others are on the workspace, among them a group it may well be in.
        var access = new Dictionary<Guid, IReadOnlyList<Grant>>
        {
            [Alder] = [new Grant("someone.else@example.test", "Someone Else", PrincipalKind.User, "Admin"), new Grant(Guid.NewGuid().ToString(), "Fleet admins", PrincipalKind.Group, "Admin")],
        };
        var check = RightsChecker.Check(plan, Facts(access: access)).ShouldHaveSingleItem();
        (check.What, check.Status).ShouldBe(("Publish, delete or refresh content, delete the workspace", RightStatus.Unknown));
        check.Detail.ShouldBe("As of the last import it is not listed on the workspace itself. It may still have a role through a group, which PBI-Ops cannot see.");

        // Nobody imported at all, and an identity PBI-Ops could not name, are unknown too.
        RightsChecker.Check(plan, Facts()).ShouldHaveSingleItem().Status.ShouldBe(RightStatus.Unknown);
        var nobody = RightsChecker.Check(plan, Facts(new RightsIdentity(ConnectionKind.ManagedIdentity, null, null, null), access: access)).ShouldHaveSingleItem();
        (nobody.Status, nobody.Detail.StartsWith("PBI-Ops could not tell who it signs in as")).ShouldBe((RightStatus.Unknown, true));

        // A group that happens to carry the same ID as the identity is not the identity.
        var asGroup = Listed(Alder, ObjectId.ToString(), "Admin", PrincipalKind.Group);
        RightsChecker.Check(plan, Facts(Principal, access: asGroup)).ShouldHaveSingleItem().Status.ShouldBe(RightStatus.Unknown);
    }

    [Fact]
    public void A_service_principal_is_found_by_its_object_id_or_its_client_id_and_its_highest_role_counts()
    {
        var plan = new FleetOperation[] { new DeleteWorkspace(ItemRef.Existing(Alder), "ACME-PROD-Alder", 1, 0) };

        foreach (var id in new[] { ObjectId.ToString(), ClientId.ToString().ToUpperInvariant() })
        {
            RightsChecker.Check(plan, Facts(Principal, access: Listed(Alder, id, "Admin", PrincipalKind.App))).ShouldHaveSingleItem().Status.ShouldBe(RightStatus.Ok);
        }

        var twice = new Dictionary<Guid, IReadOnlyList<Grant>>
        {
            [Alder] = [new Grant(ObjectId.ToString(), "fleet", PrincipalKind.App, "Viewer"), new Grant(ClientId.ToString(), "fleet", PrincipalKind.App, "Admin")],
        };
        var check = RightsChecker.Check(plan, Facts(Principal, access: twice)).ShouldHaveSingleItem();
        (check.Status, check.Detail).ShouldBe((RightStatus.Ok, "As of the last import it is listed as Admin."));
    }

    [Fact]
    public void Workspaces_that_get_the_same_answer_are_one_line_however_many_there_are()
    {
        var workspaces = Enumerable.Range(1, 76).Select(i => (Id: Guid.NewGuid(), Name: $"ACME-PROD-Customer{i:00}")).ToList();
        var plan = workspaces.Select(x => (FleetOperation)Publish(x.Id, x.Name)).ToList();

        // Listed as Admin on five of them, as Viewer on one, and not listed on the other seventy.
        var access = workspaces.Take(5).ToDictionary(x => x.Id, x => (IReadOnlyList<Grant>)[new Grant("ada@example.test", "Ada", PrincipalKind.User, "Admin")]);
        access[workspaces[5].Id] = [new Grant("ada@example.test", "Ada", PrincipalKind.User, "Viewer")];

        var checks = RightsChecker.Check(plan, Facts(access: access));

        checks.Select(x => (x.Subject, x.Status)).ShouldBe(
        [
            ("Workspace ACME-PROD-Customer06", RightStatus.Missing),
            ("70 workspaces", RightStatus.Unknown),
            ("5 workspaces", RightStatus.Ok),
        ]);
        checks[1].Detail.ShouldEndWith("They are ACME-PROD-Customer07, ACME-PROD-Customer08, ACME-PROD-Customer09 and 67 more.");
        checks[2].Detail.ShouldBe("As of the last import it is listed as Admin. They are ACME-PROD-Customer01, ACME-PROD-Customer02, ACME-PROD-Customer03 and 2 more.");
    }

    [Fact]
    public void A_workspace_the_plan_itself_creates_is_not_asked_about()
    {
        FleetOperation[] plan =
        [
            new CreateWorkspace("ACME-PROD-Newco", Capacity, "main"),
            new GrantAccess(ItemRef.CreatedBy(1), "ACME-PROD-Newco", "bo@example.test", "Bo", PrincipalKind.User, "Admin"),
            new PublishItem(ItemRef.CreatedBy(1), "ACME-PROD-Newco", "Statement", CatalogKind.PaginatedReport, Guid.NewGuid(), "1", Replaces: false),
        ];

        RightsChecker.Check(plan, Facts(capacities: new() { [Capacity] = CapacityRight.Admin })).Select(x => x.Subject).ShouldBe(["The tenant", "Capacity main"]);
        RightsChecker.WorkspacesOf(plan).ShouldBeEmpty();
        RightsChecker.CapacitiesOf(plan).ShouldBe([Capacity]);
    }

    [Fact]
    public void A_gateway_is_judged_by_what_power_bi_answered_when_asked_for_it()
    {
        FleetOperation[] plan =
        [
            new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", Gateway, "main-gateway", "db;newco", "Basic"),
            new BindToConnection(ItemRef.CreatedBy(9), "ACME-PROD-Newco", null, "Statement", CatalogKind.PaginatedReport, ItemRef.CreatedBy(1), "ACME-PROD-Newco-Pg", Gateway),
            new BindToConnection(ItemRef.CreatedBy(9), "ACME-PROD-Newco", null, "Sales", CatalogKind.SemanticModel, ItemRef.CreatedBy(1), "ACME-PROD-Newco-Pg", Gateway),
            new DeleteConnection(Guid.NewGuid(), Gateway, "ACME-PROD-Oldco-Pg"),
        ];
        RightsChecker.GatewaysOf(plan).ShouldBe([Gateway]);

        RightCheck With(RightAnswer? answer) =>
            RightsChecker.Check(plan, Facts(gateways: answer is null ? [] : new() { [Gateway] = answer })).ShouldHaveSingleItem();

        var ok = With(new RightAnswer(RightStatus.Ok));
        (ok.Subject, ok.What, ok.Status).ShouldBe(("Gateway main-gateway", "Create 1 connection, delete 1 connection, point 2 items at a connection", RightStatus.Ok));

        var refused = With(new RightAnswer(RightStatus.Missing, "Power BI does not hand this gateway over to it (403)."));
        (refused.Status, refused.Detail).ShouldBe((RightStatus.Missing,
            "Power BI does not hand this gateway over to it (403). Creating, deleting and using connections on a gateway needs admin permissions on that gateway."));

        With(new RightAnswer(RightStatus.Unknown, "Power BI asked to slow down.")).Status.ShouldBe(RightStatus.Unknown);
        // Not asked is not the same as allowed.
        With(null).Status.ShouldBe(RightStatus.Unknown);
    }

    [Fact]
    public void A_step_that_names_no_gateway_cannot_be_carried_out_and_is_said_to_be_missing()
    {
        FleetOperation[] plan = [new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", null, null, "db;newco", "Basic")];

        var check = RightsChecker.Check(plan, Facts()).ShouldHaveSingleItem();

        (check.Subject, check.What, check.Status).ShouldBe(("No gateway", "Create 1 connection", RightStatus.Missing));
        RightsChecker.GatewaysOf(plan).ShouldBeEmpty();
    }

    [Fact]
    public void In_the_demo_fleet_everything_is_ok()
    {
        FleetOperation[] plan =
        [
            new CreateWorkspace("DEMO-Newco", Capacity, "demo"),
            Publish(Alder, "DEMO-Alder"),
            new CreateConnection("DEMO-Newco-Pg", "PostgreSql", Gateway, "main-gateway", "db;newco", "Basic"),
        ];
        var demo = new RightsFacts(new RightsIdentity(ConnectionKind.Simulator, null, null, null), null, new Dictionary<Guid, IReadOnlyList<Grant>>(), new Dictionary<Guid, RightAnswer>(), new Dictionary<Guid, string>(), Demo: true);

        var checks = RightsChecker.Check(plan, demo);

        checks.Count.ShouldBe(4);
        checks.ShouldAllBe(x => x.Status == RightStatus.Ok && x.Detail == RightsChecker.DemoDetail);
    }

    [Fact]
    public void Who_a_token_was_issued_to_is_read_without_trusting_it_and_nonsense_reads_as_nobody()
    {
        static string Jwt(string payload) => $"e30.{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.signature";

        TokenClaims.Read(Jwt($$"""{"oid":"{{ObjectId}}","appid":"{{ClientId}}","tid":"x"}""")).ShouldBe(new TokenClaims(ObjectId.ToString(), ClientId.ToString(), null));
        TokenClaims.Read(Jwt($$"""{"oid":"{{ObjectId}}","azp":"{{ClientId}}","upn":"ada@example.test"}""")).ShouldBe(new TokenClaims(ObjectId.ToString(), ClientId.ToString(), "ada@example.test"));

        foreach (var nonsense in new[] { null, "", "not-a-token", "a.b.c", Jwt("[1,2]"), Jwt("""{"oid":5}""") })
        {
            TokenClaims.Read(nonsense).ShouldBe(TokenClaims.None);
        }

        // A person is found by the address they sign in with; an application signed in through the Azure CLI is not a person.
        Person.IsPerson.ShouldBeTrue();
        Principal.IsPerson.ShouldBeFalse();
        new RightsIdentity(ConnectionKind.AzureCli, ClientId.ToString(), null, null).IsPerson.ShouldBeFalse();
    }
}
