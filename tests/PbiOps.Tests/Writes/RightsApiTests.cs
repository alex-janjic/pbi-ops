using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.Data;
using PbiOps.PowerBi.Http;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Writes;

/// <summary>
/// The rights check over the whole server, with Power BI a stand-in: what is asked
/// of it, what comes back to the operator, and that asking changes nothing.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RightsApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid MainGateway = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    private static readonly Guid OtherGateway = Guid.Parse("a0000000-0000-4000-8000-000000000002");
    private static readonly Guid Alder = Guid.Parse("b0000000-0000-4000-8000-000000000001");
    private static readonly Guid Birch = Guid.Parse("b0000000-0000-4000-8000-000000000002");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed record Start(FleetServerFactory Factory, HttpClient Owner, FakeTenant Tenant, Guid ConnectionId);

    /// <summary>
    /// A server connected to a real tenant, as far as it can tell, with two customers imported and two gateways in scope.
    /// </summary>
    /// <param name="capacityRight">What Power BI says the identity may do with the capacity. Null for a tenant whose capacities cannot be read.</param>
    private async Task<Start> Connected(string? capacityRight = "Admin", string mode = "ReadWrite")
    {
        // Reading goes through the guarded pipeline in replay mode: it answers from this folder and sends nothing.
        var snapshots = Directory.CreateTempSubdirectory("pbiops-rights-").FullName;
        if (capacityRight is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.powerbi.com/v1.0/myorg/capacities");
            var body = JsonSerializer.Serialize(new
            {
                value = new[]
                {
                    new { id = Capacity.ToString().ToUpperInvariant(), displayName = "capacity", sku = "F64", state = "Active", region = "West Europe", capacityUserAccessRight = capacityRight, admins = Array.Empty<string>() },
                },
            });
            await File.WriteAllTextAsync(
                Path.Combine(snapshots, await ReplayHandler.FileNameAsync(request, "capacities", Cancel)),
                JsonSerializer.Serialize(new { Status = 200, ContentType = "application/json", Body = body }), Cancel);
        }

        var tenant = new FakeTenant { AcceptedToken = FakeCredential.Jwt };
        var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
            WriteNetwork = tenant,
            Settings = { ["PowerBi:Snapshot:Directory"] = snapshots },
        };

        var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.SingleAsync(Cancel);
        connection.SetScope([new CapacityInfo(Capacity, "capacity", "F64", "West Europe", "Active", 2)]);
        connection.ConfirmNamingRule(new NamingRule([new NamingPrefix("ACME-PROD-", "PROD")]));

        var run = Guid.NewGuid();
        foreach (var (id, name) in new[] { (Alder, "Alder"), (Birch, "Birch") })
        {
            var customer = Customer.Create(connection.Id, name.ToLowerInvariant(), name, DateTimeOffset.UtcNow);
            var workspace = Workspace.Create(connection.Id, new WorkspaceInfo(id, Capacity, $"ACME-PROD-{name}", "Active", [], [], []), run);
            workspace.AssignTo(customer.Id, "PROD");
            db.AddRange(customer, workspace);
        }

        // The identity is an Admin of Alder itself. On Birch only a group is, which it may or may not be in.
        db.AddRange(
            WorkspaceAccess.Create(Alder, new WorkspaceAccessInfo(FakeCredential.Account.ToUpperInvariant(), "The operator", PrincipalKind.User, "Admin")),
            WorkspaceAccess.Create(Birch, new WorkspaceAccessInfo(Guid.NewGuid().ToString(), "Fleet admins", PrincipalKind.Group, "Admin")),
            Gateway.Create(connection.Id, new GatewayInfo(MainGateway, "main-gateway", "Resource"), run),
            Gateway.Create(connection.Id, new GatewayInfo(OtherGateway, "other-gateway", "Resource"), run));
        await db.SaveChangesAsync(Cancel);

        return new Start(factory, owner, tenant, connection.Id);
    }

    /// <summary>A plan that needs a little of everything: a capacity, two workspaces that exist, and two gateways.</summary>
    private static async Task<Guid> PlanOfEverything(Start start)
    {
        await using var scope = start.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var plan = ChangePlan.Create(
            start.ConnectionId, PlanKind.Onboard,
            new PlanDraft("A little of everything",
            [
                new StepDraft(new CreateWorkspace("ACME-PROD-Newco", Capacity, "capacity"), null, "Newco"),
                new StepDraft(new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", MainGateway, "main-gateway", "db;newco", "Basic"), null, "Newco"),
                new StepDraft(new PublishItem(ItemRef.Existing(Alder), "ACME-PROD-Alder", "Statement", CatalogKind.PaginatedReport, Guid.NewGuid(), "2", Replaces: true), null, "Alder"),
                new StepDraft(new PublishItem(ItemRef.Existing(Birch), "ACME-PROD-Birch", "Statement", CatalogKind.PaginatedReport, Guid.NewGuid(), "2", Replaces: true), null, "Birch"),
                new StepDraft(new DeleteConnection(Guid.NewGuid(), OtherGateway, "ACME-PROD-Oldco-Pg"), null, "Oldco"),
            ], []),
            "owner@example.com", DateTimeOffset.UtcNow);
        db.Add(plan);
        await db.SaveChangesAsync(Cancel);
        return plan.Id;
    }

    private static async Task<List<MicrosoftRequest>> Receipt(FleetServerFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.AsNoTracking().OrderBy(x => x.At).ToListAsync(Cancel);
    }

    private static async Task<PlanRightsResponse> Check(HttpClient client, Guid planId)
    {
        var response = await client.PostAsync($"/api/plans/{planId}/rights", null, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanRightsResponse>(Json, Cancel))!;
    }

    [Fact]
    public async Task Before_a_plan_is_applied_it_is_said_which_rights_are_there_which_are_missing_and_which_cannot_be_told()
    {
        var start = await Connected(capacityRight: "None");
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var planId = await PlanOfEverything(start);
        // Power BI hands the first gateway over and refuses the second.
        start.Tenant.FailNext($"^GET /v1\\.0/myorg/gateways/{OtherGateway}$", HttpStatusCode.Forbidden);
        var before = (await Receipt(factory)).Count;

        var rights = await Check(owner, planId);

        rights.CheckedAs.ShouldBe(FakeCredential.Account);
        rights.Checks.Select(x => (x.Status, x.Subject, x.What)).ShouldBe(
        [
            (RightStatus.Missing, "Capacity capacity", "Put 1 workspace on it"),
            (RightStatus.Missing, "Gateway other-gateway", "Delete 1 connection"),
            (RightStatus.Unknown, "The tenant", "Create 1 workspace"),
            (RightStatus.Unknown, "Workspace ACME-PROD-Birch", "Publish, delete or refresh content"),
            (RightStatus.Ok, "Workspace ACME-PROD-Alder", "Publish, delete or refresh content"),
            (RightStatus.Ok, "Gateway main-gateway", "Create 1 connection"),
        ]);
        rights.Checks[0].Detail.ShouldStartWith("It can see this capacity and has no rights on it.");
        rights.Checks[1].Detail.ShouldStartWith("Power BI does not hand this gateway over to it (403).");
        rights.Checks[3].Detail.ShouldContain("It may still have a role through a group, which PBI-Ops cannot see.");
        rights.Checks[4].Detail.ShouldBe("As of the last import it is listed as Admin.");

        // What was asked of Power BI: the capacities, and each gateway once. All of it reads, all of it on the receipt.
        start.Tenant.Calls.ShouldBe([("GET", $"/v1.0/myorg/gateways/{MainGateway}"), ("GET", $"/v1.0/myorg/gateways/{OtherGateway}")], ignoreOrder: true);
        var asked = (await Receipt(factory)).Skip(before).ToList();
        asked.ShouldAllBe(x => x.Method == "GET");
        asked.Select(x => (x.Route, x.Outcome, x.Status)).ShouldBe(
            [("capacities", RequestOutcome.Replayed, 200), ("gateways/{gw}", RequestOutcome.Sent, 200), ("gateways/{gw}", RequestOutcome.Sent, 403)], ignoreOrder: true);

        // Nothing was changed by asking: the plan is the draft it was, and nothing exists that did not.
        var plan = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{planId}", Json, Cancel))!;
        (plan.Plan.Status, plan.Plan.Done, plan.CanApply).ShouldBe((PlanStatus.Draft, 0, true));
        (start.Tenant.Workspaces.Count, start.Tenant.Datasources.Count).ShouldBe((0, 0));

        // Whoever can read the plan can ask, a stranger cannot, and it is on record that it was asked.
        (await owner.PostAsJsonAsync("/api/operators", new { email = "viewer@example.com", role = "Viewer", password = "a first long password" }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        using var viewer = factory.CreateClient();
        (await viewer.PostAsJsonAsync("/api/session", new SignInRequest("viewer@example.com", "a first long password"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Check(viewer, planId)).Checks.Count.ShouldBe(6);
        (await viewer.PostAsJsonAsync($"/api/plans/{planId}/apply", new { confirm = "x" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var stranger = factory.CreateClient();
        (await stranger.PostAsync($"/api/plans/{planId}/rights", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await using var scope = factory.Services.CreateAsyncScope();
        var audit = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().AuditEvents.AsNoTracking().Where(x => x.Action == "CheckPlanRights" && x.Status == 200).ToListAsync(Cancel);
        audit.Select(x => x.Actor).ShouldBe(["owner@example.com", "viewer@example.com"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("Admin", "It has admin rights on this capacity.")]
    [InlineData("Assign", "It has assign permissions on this capacity.")]
    public async Task A_capacity_the_identity_may_assign_to_is_ok(string right, string detail)
    {
        var start = await Connected(capacityRight: right);
        await using var factory = start.Factory;
        using var owner = start.Owner;

        var rights = await Check(owner, await PlanOfEverything(start));

        var capacity = rights.Checks.Single(x => x.Subject == "Capacity capacity");
        (capacity.Status, capacity.Detail).ShouldBe((RightStatus.Ok, detail));
        // Both gateways are handed over this time.
        rights.Checks.Where(x => x.Subject.StartsWith("Gateway")).ShouldAllBe(x => x.Status == RightStatus.Ok);
        rights.Checks.ShouldNotContain(x => x.Status == RightStatus.Missing);
    }

    [Fact]
    public async Task A_gateway_put_in_scope_by_hand_is_asked_about_and_named_as_the_owner_chose_it_though_it_was_never_imported()
    {
        var start = await Connected();
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var byHand = Guid.Parse("a0000000-0000-4000-8000-0000000000aa");
        var nowhere = Guid.Parse("a0000000-0000-4000-8000-0000000000bb");

        Guid planId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            // Nothing reads through it yet, so no import has seen it: it is in scope because the owner said so.
            (await db.Connections.SingleAsync(Cancel)).SetGateways([new GatewayInfo(byHand, "new-gateway", "Resource")]);
            var plan = ChangePlan.Create(
                start.ConnectionId, PlanKind.Onboard,
                new PlanDraft("Onboard Newco",
                [
                    new StepDraft(new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", byHand, "a name the plan was written with", "db;newco", "Basic"), null, "Newco"),
                    new StepDraft(new DeleteConnection(Guid.NewGuid(), nowhere, "ACME-PROD-Oldco-Pg"), null, "Oldco"),
                ], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            db.Add(plan);
            await db.SaveChangesAsync(Cancel);
            planId = plan.Id;
        }

        var rights = await Check(owner, planId);

        var chosen = rights.Checks.Single(x => x.What == "Create 1 connection");
        (chosen.Subject, chosen.Status).ShouldBe(("Gateway new-gateway", RightStatus.Ok));

        // A gateway that is in scope neither way is stopped by PBI-Ops's own guard. Power BI is never asked about it.
        var outside = rights.Checks.Single(x => x.What == "Delete 1 connection");
        (outside.Subject, outside.Status).ShouldBe(($"Gateway {nowhere}", RightStatus.Missing));
        outside.Detail.ShouldStartWith("PBI-Ops may not use this gateway:");
        start.Tenant.Calls.ShouldBe([("GET", $"/v1.0/myorg/gateways/{byHand}")]);
    }

    [Fact]
    public async Task What_cannot_be_read_or_reached_is_unknown_and_never_passed_off_as_fine_or_as_missing()
    {
        // No answer for the capacities at all, and Power BI is busy when asked for a gateway.
        var start = await Connected(capacityRight: null);
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var planId = await PlanOfEverything(start);
        start.Tenant.FailNext($"^GET /v1\\.0/myorg/gateways/{MainGateway}$", HttpStatusCode.ServiceUnavailable);
        start.Tenant.FailNext($"^GET /v1\\.0/myorg/gateways/{OtherGateway}$", HttpStatusCode.TooManyRequests);

        var rights = await Check(owner, planId);

        var capacity = rights.Checks.Single(x => x.Subject == "Capacity capacity");
        (capacity.Status, capacity.Detail).ShouldBe((RightStatus.Unknown, "The capacities could not be read just now, so this could not be checked."));
        rights.Checks.Where(x => x.Subject.StartsWith("Gateway")).Select(x => (x.Status, x.Detail.Split(". ")[0])).ShouldBe(
            [(RightStatus.Unknown, "Power BI did not answer properly (503)"), (RightStatus.Unknown, "Power BI asked to slow down")], ignoreOrder: true);
        rights.Checks.ShouldNotContain(x => x.Status == RightStatus.Missing);
    }

    [Fact]
    public async Task Where_no_plan_can_be_applied_nothing_is_checked_and_nothing_is_asked_of_power_bi()
    {
        var start = await Connected(mode: "ReadOnly");
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var planId = await PlanOfEverything(start);
        var before = (await Receipt(factory)).Count;

        var locked = await owner.PostAsync($"/api/plans/{planId}/rights", null, Cancel);
        locked.StatusCode.ShouldBe(HttpStatusCode.Locked);
        var problem = (await locked.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        (problem.Title, problem.Detail!.StartsWith("This connection is read-only.")).ShouldBe(("Applying changes is locked.", true));

        // Limited to its own workspaces, this plan reaches further than it may, and stays locked the same way.
        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ManagedOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var refused = await owner.PostAsync($"/api/plans/{planId}/rights", null, Cancel);
        refused.StatusCode.ShouldBe(HttpStatusCode.Locked);
        (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("This plan stays locked.");

        // A plan that is over has nothing left to check, and one that does not exist is not found.
        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadWrite" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            (await db.ChangePlans.SingleAsync(x => x.Id == planId, Cancel)).Pause("Stopped between two waves.");
            await db.SaveChangesAsync(Cancel);
        }

        (await owner.PostAsync($"/api/plans/{planId}/cancel", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var over = await owner.PostAsync($"/api/plans/{planId}/rights", null, Cancel);
        over.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await over.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("There is nothing left to check.");
        (await owner.PostAsync($"/api/plans/{Guid.NewGuid()}/rights", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        start.Tenant.Calls.ShouldBeEmpty();
        (await Receipt(factory)).Count.ShouldBe(before);
    }

    [Fact]
    public async Task In_the_demo_fleet_there_is_nothing_to_lack_and_power_bi_is_not_asked()
    {
        var tenant = new FakeTenant();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WriteNetwork = tenant };
        using var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        Guid planId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var connection = await db.Connections.SingleAsync(Cancel);
            var plan = ChangePlan.Create(
                connection.Id, PlanKind.Onboard,
                new PlanDraft("Onboard Newco",
                [
                    new StepDraft(new CreateWorkspace("DEMO-Newco", Capacity, "demo"), null, "Newco"),
                    new StepDraft(new CreateConnection("DEMO-Newco-Pg", "PostgreSql", MainGateway, "demo-gateway", "db;newco", "Basic"), null, "Newco"),
                ], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            db.Add(plan);
            await db.SaveChangesAsync(Cancel);
            planId = plan.Id;
        }

        var rights = await Check(owner, planId);

        rights.CheckedAs.ShouldBe("the demo fleet");
        rights.Checks.Select(x => x.Subject).ShouldBe(["The tenant", "Capacity demo", "Gateway demo-gateway"]);
        rights.Checks.ShouldAllBe(x => x.Status == RightStatus.Ok && x.Detail == RightsChecker.DemoDetail);
        tenant.Calls.ShouldBeEmpty();
        (await Receipt(factory)).ShouldBeEmpty();
    }
}
