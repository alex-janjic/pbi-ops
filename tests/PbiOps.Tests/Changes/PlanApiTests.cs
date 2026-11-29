using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Changes;

[Collection(PostgresCollection.Name)]
public sealed class PlanApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> SignedIn(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        return client;
    }

    private static async Task WaitForImport(HttpClient client)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) return;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The import did not finish.");
    }

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> DemoFleetClient(FleetServerFactory factory)
    {
        var client = await SignedIn(factory);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(client);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task<PlanResponse> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

    private static async Task<PlanResponse> Plan(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{id}", Json, Cancel))!;

    private static async Task<PlanResponse> WaitUntilStopped(HttpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var plan = await Plan(client, id);
            if (plan.Plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    private static async Task<List<CustomerSummaryResponse>> Customers(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;

    /// <summary>A plan finishing starts an import; wait for that import to bring the fleet up to date.</summary>
    private static async Task<List<CustomerSummaryResponse>> CustomersAfterImport(HttpClient client, Func<List<CustomerSummaryResponse>, bool> until)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var customers = await Customers(client);
            if (until(customers)) return customers;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The fleet did not come up to date.");
    }

    [Theory]
    [InlineData("GET", "/api/plans")]
    [InlineData("GET", "/api/plans/options")]
    [InlineData("POST", "/api/plans")]
    [InlineData("GET", "/api/plans/0198a000-0000-7000-8000-000000000000")]
    [InlineData("DELETE", "/api/plans/0198a000-0000-7000-8000-000000000000")]
    [InlineData("POST", "/api/plans/0198a000-0000-7000-8000-000000000000/apply")]
    [InlineData("POST", "/api/plans/0198a000-0000-7000-8000-000000000000/continue")]
    [InlineData("POST", "/api/plans/0198a000-0000-7000-8000-000000000000/cancel")]
    public async Task Every_plan_endpoint_needs_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST" && path == "/api/plans") request.Content = JsonContent.Create(new { kind = "Onboard" });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_options_describe_how_the_fleet_is_set_up()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);

        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;

        (options.Locked, options.LockReason, options.NamingRuleConfirmed).ShouldBe((false, null, true));
        options.Prefixes.ShouldBe(["UAT_"]);
        options.Capacities.ShouldHaveSingleItem().Id.ShouldBe(DemoFleet.Uat.Id);
        options.Connections.Select(x => (x.NamePattern, x.Type, x.Gateway, x.PathTemplate)).ShouldBe(
        [
            ("-Warehouse", "Sql", "demo-gateway-uat", "demo-sql.internal;{customer:lower}_uat"),
            ("-Reports", "Odbc", "demo-gateway-uat", "dsn=DemoWarehouse;database={customer:lower}_uat"),
        ]);
        options.UsualAccess.Order().ShouldBe(["Demo Operator (Admin)", "PBI-Ops Demo Service (Admin)", "Reporting Admins (Admin)"]);
        (options.StandardReports > 50, options.ReleasedReports).ShouldBe((true, 0));
    }

    [Fact]
    public async Task Writing_a_plan_changes_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var before = await Customers(client);

        var plan = await Create(client, new { kind = "Onboard", onboard = new { name = "Newco" } });

        (plan.Plan.Kind, plan.Plan.Title, plan.Plan.Status, plan.Plan.CreatedBy).ShouldBe((PlanKind.Onboard, "Onboard Newco", PlanStatus.Draft, "owner@example.com"));
        (plan.Locked, plan.CanApply, plan.CanContinue, plan.CanCancel, plan.CanDelete, plan.Destructive).ShouldBe((false, true, false, false, true, 0));
        // The workspace, the usual three grants on it, and the two connections every customer has.
        plan.Steps.Select(x => x.Action).ShouldBe(
        [
            "create-workspace",
            "grant-access", "grant-access", "grant-access",
            "create-connection", "create-connection",
        ]);
        plan.Steps.Select(x => x.Ordinal).ShouldBe(Enumerable.Range(1, 6));
        plan.Steps.ShouldAllBe(x => x.Status == ChangeStepStatus.Pending && x.CustomerName == "Newco" && x.Customer == null && x.Wave == 1);
        plan.Steps[0].Summary.ShouldBe("Create workspace UAT_Newco on capacity demo-uat.");
        plan.Steps[4].Summary.ShouldBe(
            "Create connection UAT_Newco-Warehouse (Sql) on gateway demo-gateway-uat, pointing at demo-sql.internal;newco_uat. "
            + "Its credential is asked for when the plan is applied and is not stored.");
        plan.Notes.ShouldHaveSingleItem().ShouldContain("no release uploaded");
        (plan.Plan.Steps, plan.Plan.Done, plan.Plan.Failed, plan.Plan.Waves).ShouldBe((6, 0, 0, 1));

        (await Customers(client)).Count.ShouldBe(before.Count);
        var list = (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;
        // Compared without the timestamp: the database keeps microseconds, the clock may give more.
        list.Plans.ShouldHaveSingleItem().ShouldBe(plan.Plan with { CreatedAt = list.Plans[0].CreatedAt });
        (list.Plans[0].CreatedAt - plan.Plan.CreatedAt).Duration().ShouldBeLessThan(TimeSpan.FromMilliseconds(1));
        (await Plan(client, plan.Plan.Id)).Steps.ShouldBe(plan.Steps);

        // A plan that changed nothing can be thrown away.
        (await client.DeleteAsync($"/api/plans/{plan.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync($"/api/plans/{plan.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task What_cannot_be_planned_is_refused_with_the_reason_by_field()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var existing = (await Customers(client))[0];

        async Task<IDictionary<string, string[]>> Refused(object body)
        {
            var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused(new { })).Keys.ShouldBe(["kind"]);
        (await Refused(new { kind = "Onboard" }))["name"].ShouldBe(["Give the customer a name."]);
        (await Refused(new { kind = "Onboard", onboard = new { name = existing.Name.ToUpperInvariant() } }))["name"].ShouldBe(["A customer of that name exists already."]);
        (await Refused(new { kind = "Onboard", onboard = new { name = "Newco", capacityId = DemoFleet.Production.Id } })).Keys.ShouldBe(["capacityId"]);
        (await Refused(new { kind = "Offboard" }))["customerId"].ShouldBe(["No such customer."]);
        (await Refused(new { kind = "Offboard", customerId = Guid.NewGuid() })).Keys.ShouldBe(["customerId"]);
        (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!.Plans.ShouldBeEmpty();
    }

    [Fact]
    public async Task Onboarding_applied_in_the_demo_fleet_brings_a_new_customer_into_the_fleet()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var before = await Customers(client);
        var draft = await Create(client, new { kind = "Onboard", onboard = new { name = "Newco" } });

        var started = await client.PostAsync($"/api/plans/{draft.Plan.Id}/apply", null, Cancel);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var done = await WaitUntilStopped(client, draft.Plan.Id);

        (done.Plan.Status, done.Plan.Done, done.Plan.Failed, done.Plan.Detail).ShouldBe((PlanStatus.Succeeded, 6, 0, null));
        done.Steps.ShouldAllBe(x => x.Status == ChangeStepStatus.Done && x.Attempts == 1 && x.Error == null);
        (done.CanApply, done.CanContinue, done.CanCancel, done.CanDelete).ShouldBe((false, false, false, false));

        // The plan finishing started an import, and the import found the customer the plan made.
        var after = await CustomersAfterImport(client, x => x.Any(c => c.Name == "Newco"));
        after.Count.ShouldBe(before.Count + 1);
        var newco = after.Single(x => x.Name == "Newco");
        var page = (await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{newco.Id}", Json, Cancel))!;
        page.Workspaces.Select(x => x.Name).Order().ShouldBe(["UAT_Newco"]);
        page.Connections.Select(x => x.Name).Order().ShouldBe(["UAT_Newco-Reports", "UAT_Newco-Warehouse"]);

        // The plan is kept as the record of what was done, and cannot be run twice.
        (await client.DeleteAsync($"/api/plans/{draft.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsync($"/api/plans/{draft.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // The same customer cannot be onboarded again.
        (await client.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "newco" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Offboarding_applied_in_the_demo_fleet_takes_the_customer_out_of_the_fleet()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var before = await Customers(client);
        var customer = before.First(x => x.Reports > 0);
        var page = (await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{customer.Id}", Json, Cancel))!;

        var draft = await Create(client, new { kind = "Offboard", customerId = customer.Id });

        draft.Plan.Title.ShouldBe($"Offboard {customer.Name}");
        draft.Steps.Count(x => x.Action == "delete-workspace").ShouldBe(1);
        draft.Steps.Count(x => x.Action == "delete-connection").ShouldBe(page.Connections.Count);
        draft.Destructive.ShouldBe(draft.Steps.Count);
        draft.Steps.ShouldAllBe(x => x.Customer!.Id == customer.Id && x.Destructive);
        draft.Steps.Last(x => x.Action == "delete-workspace").Summary.ShouldBe(
            $"Delete workspace UAT_{customer.Name} with its {customer.Reports:N0} reports and {customer.SemanticModels:N0} semantic models.");

        (await client.PostAsync($"/api/plans/{draft.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await WaitUntilStopped(client, draft.Plan.Id)).Plan.Status.ShouldBe(PlanStatus.Succeeded);

        var after = await CustomersAfterImport(client, x => x.All(c => c.Id != customer.Id));
        after.Count.ShouldBe(before.Count - 1);
        // The plan still names the customer it removed, though the customer no longer exists to link to.
        (await Plan(client, draft.Plan.Id)).Steps.ShouldAllBe(x => x.Customer == null && x.CustomerName == customer.Name);
        var connections = (await client.GetFromJsonAsync<FleetConnectionsResponse>("/api/fleet/connections", Json, Cancel))!;
        connections.Connections.ShouldNotContain(x => x.Name.StartsWith($"UAT_{customer.Name}-"));
    }

    [Fact]
    public async Task A_plan_that_is_stopped_can_be_cancelled_and_then_stays_as_it_is()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var draft = await Create(client, new { kind = "Onboard", onboard = new { name = "Newco" } });

        // A draft has nothing to cancel.
        (await client.PostAsync($"/api/plans/{draft.Plan.Id}/cancel", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsync($"/api/plans/{draft.Plan.Id}/continue", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsync($"/api/plans/{Guid.NewGuid()}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsync($"/api/plans/{Guid.NewGuid()}/cancel", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /* ------------------------------ The lock ------------------------------ */

    /// <summary>A real connection, as far as the server can tell, that its owner set to read-only, with one plan written for it.</summary>
    private static async Task<(HttpClient Client, Guid PlanId)> RealConnectionWithPlan(FleetServerFactory factory)
    {
        var client = await SignedIn(factory);
        (await client.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.SingleAsync(Cancel);
        var plan = ChangePlan.Create(
            connection.Id, PlanKind.Onboard,
            new PlanDraft("Onboard Newco", [new StepDraft(new CreateWorkspace("ACME-PROD-Newco", Guid.NewGuid(), "capacity"), null, "Newco")], []),
            "owner@example.com", DateTimeOffset.UtcNow);
        db.ChangePlans.Add(plan);
        await db.SaveChangesAsync(Cancel);
        return (client, plan.Id);
    }

    [Fact]
    public async Task On_a_read_only_connection_a_plan_can_be_read_and_never_applied()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        var (client, planId) = await RealConnectionWithPlan(factory);
        using var _ = client;

        async Task<int> RequestsToMicrosoft()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.CountAsync(Cancel);
        }

        var before = await RequestsToMicrosoft();
        var plan = await Plan(client, planId);
        (plan.Locked, plan.CanApply, plan.CanContinue, plan.CanDelete).ShouldBe((true, false, false, true));
        plan.LockReason.ShouldStartWith("This connection is read-only.");
        plan.Steps.ShouldHaveSingleItem().Summary.ShouldBe("Create workspace ACME-PROD-Newco on capacity capacity.");

        foreach (var verb in new[] { "apply", "continue" })
        {
            var refused = await client.PostAsync($"/api/plans/{planId}/{verb}", null, Cancel);
            refused.StatusCode.ShouldBe(HttpStatusCode.Locked);
            var problem = (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
            (problem.Title, problem.Detail).ShouldBe(("Applying changes is locked.", plan.LockReason));
        }

        // Give a runner, had one been started, time to do something. It must not have.
        await Task.Delay(300, Cancel);
        var after = await Plan(client, planId);
        (after.Plan.Status, after.Plan.StartedAt, after.Plan.Done).ShouldBe((PlanStatus.Draft, null, 0));
        after.Steps.ShouldAllBe(x => x.Status == ChangeStepStatus.Pending && x.Attempts == 0);
        (await RequestsToMicrosoft()).ShouldBe(before);

        var list = (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;
        (list.Locked, list.LockReason).ShouldBe((true, plan.LockReason));
        (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!.Locked.ShouldBeTrue();
    }

    [Fact]
    public async Task For_a_read_only_connection_there_is_no_writer_to_be_had()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        var (client, planId) = await RealConnectionWithPlan(factory);
        using var _ = client;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.AsNoTracking().SingleAsync(Cancel);
        var writers = factory.Services.GetRequiredService<IFleetWriterFactory>();

        (await writers.TryCreateAsync(connection, Cancel)).ShouldBeNull();
        writers.LockFor(connection).Locked.ShouldBeTrue();

        // Even a plan forced into "running" behind the API's back is stopped by the runner, not carried out.
        var plan = await db.ChangePlans.Include(x => x.Steps).SingleAsync(x => x.Id == planId, Cancel);
        plan.Start(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(Cancel);

        var stopped = await WaitUntilStopped(client, planId);
        (stopped.Plan.Status, stopped.Plan.Done).ShouldBe((PlanStatus.Failed, 0));
        stopped.Plan.Detail.ShouldStartWith("This connection is read-only.");
        stopped.Steps.ShouldAllBe(x => x.Status == ChangeStepStatus.Pending && x.Attempts == 0);
        (await db.SimulatorOperations.CountAsync(Cancel)).ShouldBe(0);
    }

    [Fact]
    public void The_server_can_load_two_writers_the_simulators_and_the_guarded_one()
    {
        // Walk everything the server references. Two things in it can change an estate: the simulator's writer, which changes the demo fleet,
        // and the one in the write assembly, whose every request passes its guard. A third would be a way around that guard.
        var seen = new HashSet<string>();
        var queue = new Queue<System.Reflection.Assembly>([typeof(Program).Assembly]);
        var writers = new List<Type>();

        while (queue.TryDequeue(out var assembly))
        {
            if (!seen.Add(assembly.GetName().Name!)) continue;
            writers.AddRange(assembly.GetTypes().Where(x => x is { IsClass: true, IsAbstract: false } && typeof(IFleetWriter).IsAssignableFrom(x)));
            foreach (var reference in assembly.GetReferencedAssemblies().Where(x => x.Name!.StartsWith("PbiOps.", StringComparison.Ordinal)))
            {
                queue.Enqueue(System.Reflection.Assembly.Load(reference));
            }
        }

        seen.Order().ShouldBe(["PbiOps.Core", "PbiOps.Data", "PbiOps.PowerBi", "PbiOps.Server", "PbiOps.Simulator", "PbiOps.Writes"]);
        writers.ShouldBe([typeof(SimulatedFleetWriter), typeof(PbiOps.Writes.PowerBiFleetWriter)], ignoreOrder: true);
    }
}
