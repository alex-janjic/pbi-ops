using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Server.Mcp;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Mcp;

/// <summary>
/// Somebody's own AI works in PBI-Ops through the MCP server, signed in with an API key. It can read the fleet and
/// write a plan; applying one asks the person at the client, and the rules that hold on the Changes screen hold here
/// too, because a plan is written and started the same way.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class McpServerTests(PostgresFixture postgres)
{
    private const string Newest = "2026-07-28";
    private const string WithSessions = "2025-11-25";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The owner, signed in, with the demo UAT fleet imported and customers confirmed.</summary>
    private static async Task<HttpClient> Owner(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(client);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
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

    private static async Task<string> Key(HttpClient owner, string name, string scope) =>
        (await (await owner.PostAsJsonAsync("/api/keys", new { name, scope }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!.Secret;

    /// <summary>What the person at the client is asked, and what they answer.</summary>
    private sealed class Person(Func<ElicitRequestParams, ElicitResult> answer)
    {
        public List<ElicitRequestParams> Asked { get; } = [];

        public ElicitResult Answer(ElicitRequestParams request)
        {
            Asked.Add(request);
            return answer(request);
        }

        public static Person Says(string field, object value) => new(_ => new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement> { [field] = JsonSerializer.SerializeToElement(value) },
        });

        public static Person Declines() => new(_ => new ElicitResult { Action = "decline" });
    }

    /// <summary>An AI client signed in with a key. Without a person it cannot be asked anything.</summary>
    private static async Task<McpClient> Connect(FleetServerFactory factory, string? secret, Person? person = null, string protocol = Newest)
    {
        var http = factory.CreateClient();
        if (secret is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var options = new McpClientOptions { ProtocolVersion = protocol };
        if (person is not null) options.Handlers.ElicitationHandler = (request, _) => ValueTask.FromResult(person.Answer(request!));
        return await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, McpServices.Path) }, http, ownsHttpClient: true),
            options, cancellationToken: Cancel);
    }

    private static async Task<CallToolResult> Call(McpClient client, string tool, object? arguments = null) => await client.CallToolAsync(
        tool,
        arguments is null ? null : JsonSerializer.SerializeToElement(arguments, Json).EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value),
        cancellationToken: Cancel);

    private static async Task<T> Call<T>(McpClient client, string tool, object? arguments = null)
    {
        var result = await Call(client, tool, arguments);
        result.IsError.ShouldNotBe(true, Text(result));
        return JsonSerializer.SerializeToElement(result.StructuredContent).Deserialize<T>(Json)!;
    }

    private static async Task<string> Refused(McpClient client, string tool, object? arguments = null)
    {
        var result = await Call(client, tool, arguments);
        result.IsError.ShouldBe(true);
        return Text(result);
    }

    private static string Text(CallToolResult result) => string.Join(" ", result.Content.OfType<TextContentBlock>().Select(x => x.Text));

    private static async Task<PlanResponse> WaitUntilStopped(McpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 900; attempt++)
        {
            var plan = await Call<PlanResponse>(client, "get_plan", new { planId = id });
            if (plan.Plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    [Fact]
    public async Task It_is_opened_only_by_an_API_key_and_can_be_switched_off()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var body = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");

        using var nobody = factory.CreateClient();
        (await nobody.PostAsync(McpServices.Path, body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // An operator's session opens the admin API, not this.
        (await owner.PostAsync(McpServices.Path, body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await using var off = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Settings = { ["Mcp:Enabled"] = "false" } };
        using var anyone = off.CreateClient();
        (await anyone.PostAsync(McpServices.Path, body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(Newest)]
    [InlineData(WithSessions)]
    public async Task A_key_that_only_reads_sees_the_fleet_and_no_tool_that_changes_anything(string protocol)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await using var reader = await Connect(factory, await Key(owner, "assistant", "Read"), protocol: protocol);
        await using var manager = await Connect(factory, await Key(owner, "operator's assistant", "Manage"), protocol: protocol);

        var reading = (await reader.ListToolsAsync(cancellationToken: Cancel)).Select(x => x.Name).Order().ToList();
        reading.ShouldBe(
        [
            "get_customer", "get_latest_import", "get_plan", "get_plan_options", "get_release", "get_status",
            "list_customers", "list_findings", "list_packs", "list_plans", "list_releases",
        ]);
        var all = await manager.ListToolsAsync(cancellationToken: Cancel);
        all.Select(x => x.Name).Except(reading).Order().ShouldBe(["apply_plan", "set_customer_packs", "start_import", "write_plan"]);
        all.Single(x => x.Name == "apply_plan").ProtocolTool.Annotations!.DestructiveHint.ShouldBe(true);
        all.Single(x => x.Name == "get_plan").ProtocolTool.Annotations!.ReadOnlyHint.ShouldBe(true);

        var status = await Call<HostStatusResponse>(reader, "get_status");
        (status.Connected, status.Customers).ShouldBe((true, DemoFleet.UatCustomerCount));
        var customers = await Call<JsonElement>(reader, "list_customers");
        var first = (customers.ValueKind == JsonValueKind.Array ? customers : customers.GetProperty("result"))[0].Deserialize<HostCustomerResponse>(Json)!;
        (await Call<HostCustomerDetailResponse>(reader, "get_customer", new { customer = first.Name.ToUpperInvariant() })).Customer.Id.ShouldBe(first.Id);
        (await Refused(reader, "get_customer", new { customer = "nobody" })).ShouldContain("No such customer.");
        (await Call<PlanOptionsResponse>(reader, "get_plan_options")).NamingRuleConfirmed.ShouldBeTrue();

        // Asked for by name all the same, a tool that changes something is refused, and nothing is written.
        (await Should.ThrowAsync<McpException>(() => Call(reader, "write_plan", new { kind = "Onboard", onboard = new { name = "Newco" } })))
            .Message.ShouldContain("Access forbidden");
        (await Call<PlanListResponse>(reader, "list_plans")).Plans.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Newest)]
    [InlineData(WithSessions)]
    public async Task An_AI_writes_a_plan_and_only_the_person_asked_at_the_client_applies_it(string protocol)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var secret = await Key(owner, "assistant", "Manage");

        // Writing is only writing: the plan is a draft, recorded as the key's.
        await using var alone = await Connect(factory, secret, protocol: protocol);
        var plan = await Call<PlanResponse>(alone, "write_plan", new { kind = "Onboard", onboard = new { name = "Newco" } });
        (plan.Plan.Kind, plan.Plan.Status, plan.Plan.CreatedBy, plan.CanApply).ShouldBe((PlanKind.Onboard, PlanStatus.Draft, "key: assistant", true));
        plan.Steps.ShouldNotBeEmpty();
        (await Refused(alone, "write_plan", new { kind = "Onboard", onboard = new { name = "" } })).ShouldContain("name:");
        (await Refused(alone, "write_plan", new { kind = "Offboard", customer = "nobody" })).ShouldBe("No such customer.");

        // A client that cannot ask anybody cannot apply it, and has no argument to confirm with.
        var unasked = await Call<McpApplyResponse>(alone, "apply_plan", new { planId = plan.Plan.Id, confirm = true });
        unasked.Applied.ShouldBeFalse();
        unasked.NotApplied!.ShouldStartWith("This client cannot ask you to confirm");

        // Asked, the person says no: nothing moves.
        var no = Person.Declines();
        await using var declining = await Connect(factory, secret, no, protocol);
        var declined = await Call<McpApplyResponse>(declining, "apply_plan", new { planId = plan.Plan.Id });
        (declined.Applied, declined.NotApplied).ShouldBe((false, "You did not confirm, so nothing was changed. The plan is kept as it was."));
        var asked = no.Asked.ShouldHaveSingleItem();
        asked.Message.ShouldBe($"Apply \"Onboard Newco\"? It has {plan.Plan.Steps} steps for 1 customer. This changes the demo fleet only.");
        asked.RequestedSchema!.Properties["confirm"].ShouldBeOfType<ElicitRequestParams.BooleanSchema>();

        var unticked = Person.Says("confirm", false);
        await using var hesitant = await Connect(factory, secret, unticked, protocol);
        (await Call<McpApplyResponse>(hesitant, "apply_plan", new { planId = plan.Plan.Id })).Applied.ShouldBeFalse();
        (await Call<PlanResponse>(alone, "get_plan", new { planId = plan.Plan.Id })).Plan.Status.ShouldBe(PlanStatus.Draft);

        // Asked, the person says yes: the plan runs as it would from the Changes screen.
        var yes = Person.Says("confirm", true);
        await using var confirming = await Connect(factory, secret, yes, protocol);
        var applied = await Call<McpApplyResponse>(confirming, "apply_plan", new { planId = plan.Plan.Id });
        (applied.Applied, applied.NotApplied).ShouldBe((true, null));
        yes.Asked.ShouldHaveSingleItem();
        var done = await WaitUntilStopped(alone, plan.Plan.Id);
        (done.Plan.Status, done.Plan.Done, done.Plan.Failed).ShouldBe((PlanStatus.Succeeded, done.Plan.Steps, 0));

        // A plan that has run is not started again, and nobody is asked about it.
        var again = await Call<McpApplyResponse>(confirming, "apply_plan", new { planId = plan.Plan.Id });
        (again.Applied, again.NotApplied).ShouldBe((false, "This plan cannot be started. It is succeeded."));
        yes.Asked.Count.ShouldBe(1);
        (await Refused(confirming, "apply_plan", new { planId = Guid.NewGuid() })).ShouldBe("No such plan.");

        // What changed something, or tried to, is in the audit log under the key's name. Reading and being asked are not.
        var audit = (await owner.GetFromJsonAsync<AuditResponse>("/api/audit", Json, Cancel))!.Events.Where(x => x.Method == "MCP").ToList();
        audit.ShouldAllBe(x => x.Actor == "key: assistant" && x.Path == McpServices.Path);
        audit.Count(x => x.Action == "McpWritePlan" && x.Succeeded).ShouldBe(1);
        audit.Count(x => x.Action == "McpWritePlan" && !x.Succeeded).ShouldBe(2);
        audit.Count(x => x.Action == "McpApplyPlan").ShouldBe(6);
        audit.ShouldNotContain(x => x.Action == "McpGetPlan");
    }

    [Fact]
    public async Task A_plan_that_waits_for_a_second_person_is_not_put_to_the_person_at_the_client()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        (await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "EveryPlan" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var person = Person.Says("confirm", true);
        await using var client = await Connect(factory, await Key(owner, "assistant", "Manage"), person);

        var plan = await Call<PlanResponse>(client, "write_plan", new { kind = "Onboard", onboard = new { name = "Newco" } });
        var applied = await Call<McpApplyResponse>(client, "apply_plan", new { planId = plan.Plan.Id });
        applied.Applied.ShouldBeFalse();
        applied.NotApplied!.ShouldStartWith("This plan waits for a second person.");
        person.Asked.ShouldBeEmpty();
        (await Call<PlanResponse>(client, "get_plan", new { planId = plan.Plan.Id })).Plan.Status.ShouldBe(PlanStatus.Draft);
    }

    private static readonly Guid Capacity = Guid.Parse("7d0f3c1a-5b2e-4c9d-8a41-6e2f9b0c1d23");

    /// <summary>A plan for a real estate, written straight into the database: no test writes one through Power BI.</summary>
    private static async Task<Guid> RealPlan(FleetServerFactory factory, params FleetOperation[] operations)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.SingleAsync(Cancel);
        connection.SetScope([new CapacityInfo(Capacity, "capacity", "F64", "West Europe", "Active", 1)]);
        var plan = ChangePlan.Create(
            connection.Id, PlanKind.Onboard,
            new PlanDraft("Onboard Newco", [.. operations.Select(x => new StepDraft(x, null, "Newco"))], []),
            "owner@example.com", DateTimeOffset.UtcNow);
        db.ChangePlans.Add(plan);
        await db.SaveChangesAsync(Cancel);
        return plan.Id;
    }

    private static async Task<HttpClient> RealOwner(FleetServerFactory factory, string mode)
    {
        var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return owner;
    }

    [Fact]
    public async Task In_a_real_estate_the_person_types_what_the_plan_changes_and_a_wrong_answer_changes_nothing()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        using var owner = await RealOwner(factory, "ReadWrite");
        var secret = await Key(owner, "assistant", "Manage");
        var planId = await RealPlan(factory, new CreateWorkspace("ACME-PROD-Newco", Capacity, "capacity"));

        var person = Person.Says("confirm", "ACME-PROD-Oldco");
        await using var client = await Connect(factory, secret, person);
        var applied = await Call<McpApplyResponse>(client, "apply_plan", new { planId });
        applied.Applied.ShouldBeFalse();
        applied.NotApplied!.ShouldStartWith("Type what this plan changes to go on.");

        var asked = person.Asked.ShouldHaveSingleItem();
        asked.Message.ShouldBe("Apply \"Onboard Newco\"? It has 1 step for 1 customer. This changes Power BI. Type \"ACME-PROD-Newco\" to go on.");
        asked.RequestedSchema!.Properties["confirm"].ShouldBeOfType<ElicitRequestParams.StringSchema>();
        (await Call<PlanResponse>(client, "get_plan", new { planId })).Plan.Status.ShouldBe(PlanStatus.Draft);
    }

    [Fact]
    public async Task A_password_is_never_asked_for_through_the_client_and_a_locked_connection_stays_locked()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        using var owner = await RealOwner(factory, "ReadWrite");
        var person = Person.Says("confirm", "ACME-PROD-Newco");
        await using var client = await Connect(factory, await Key(owner, "assistant", "Manage"), person);

        // A plan that creates a connection needs its credential when it is applied. That is a person's, on the plan's page.
        var withConnection = await RealPlan(
            factory,
            new CreateWorkspace("ACME-PROD-Newco", Capacity, "capacity"),
            new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", Guid.NewGuid(), "gateway", "db;newco", "Basic"));
        var needsPassword = await Call<McpApplyResponse>(client, "apply_plan", new { planId = withConnection });
        needsPassword.Applied.ShouldBeFalse();
        needsPassword.NotApplied!.ShouldStartWith("This plan creates a connection that needs a username and password: ACME-PROD-Newco-Pg.");
        needsPassword.NotApplied.ShouldContain("A password is never sent through an AI client.");

        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var planId = await RealPlan(factory, new CreateWorkspace("ACME-PROD-Newco", Capacity, "capacity"));
        var locked = await Call<McpApplyResponse>(client, "apply_plan", new { planId });
        locked.Applied.ShouldBeFalse();
        locked.NotApplied!.ShouldStartWith("Applying changes is locked. This connection is read-only.");

        person.Asked.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Newest)]
    [InlineData(WithSessions)]
    public async Task A_key_works_in_its_own_tenant_and_no_other(string protocol)
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        using var owner = await Owner(factory);
        var demoKey = await Key(owner, "demo assistant", "Manage");
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ReadOnly", addTenant = true }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var realKey = await Key(owner, "real assistant", "Manage");

        await using var demo = await Connect(factory, demoKey, protocol: protocol);
        await using var real = await Connect(factory, realKey, protocol: protocol);

        (await Call<HostStatusResponse>(demo, "get_status")).Customers.ShouldBe(DemoFleet.UatCustomerCount);
        (await Call<HostStatusResponse>(real, "get_status")).Customers.ShouldBe(0);

        var plan = await Call<PlanResponse>(demo, "write_plan", new { kind = "Onboard", onboard = new { name = "Newco" } });
        (await Call<PlanListResponse>(demo, "list_plans")).Plans.ShouldHaveSingleItem().Id.ShouldBe(plan.Plan.Id);
        (await Call<PlanListResponse>(real, "list_plans")).Plans.ShouldBeEmpty();
        (await Refused(real, "get_plan", new { planId = plan.Plan.Id })).ShouldBe("No such plan.");
        (await Refused(real, "apply_plan", new { planId = plan.Plan.Id })).ShouldBe("No such plan.");
    }

    [Fact]
    public async Task Where_customers_live_in_several_environments_the_person_chooses_where_a_release_goes()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await owner.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await owner.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Empty.Id } }, Cancel);
        (await owner.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(owner);
        var rule = new NamingRuleDto([new NamingPrefixDto("ACME-PROD-", "PROD"), new NamingPrefixDto("ACME-UAT-", "UAT")]);
        (await owner.PutAsJsonAsync("/api/customers/rule", rule, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var release = (await (await owner.PostAsync("/api/releases?fileName=Monthly-Statement.rdl&version=1", file, Cancel)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        (await owner.PutAsJsonAsync("/api/catalog/decision", new { name = "Monthly-Statement", kind = "PaginatedReport", isStandard = true }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The same customer in UAT and in production, set up from the Changes screen.
        var access = new[] { new { principal = "ada@contoso.example", kind = "User", role = "Admin" } };
        foreach (var onboard in new object[] { new { name = "Contoso", prefix = "ACME-UAT-", addAccess = access }, new { name = "Contoso", prefix = "ACME-PROD-" } })
        {
            var written = (await (await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard }, Cancel)).Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
            (await owner.PostAsync($"/api/plans/{written.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            for (var attempt = 0; attempt < 900; attempt++)
            {
                written = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{written.Plan.Id}", Json, Cancel))!;
                if (written.Plan.Status != PlanStatus.Running) break;
                await Task.Delay(100, Cancel);
            }

            written.Plan.Status.ShouldBe(PlanStatus.Succeeded, written.Plan.Detail);
            await Task.Delay(300, Cancel);
            await WaitForImport(owner);
        }

        var secret = await Key(owner, "assistant", "Manage");
        var rollout = new { kind = "Rollout", rollout = new { releaseId = release.Id, target = "EveryCustomer" } };

        // Nobody to ask: the tool says which environments there are, as the API does.
        await using var alone = await Connect(factory, secret);
        (await Refused(alone, "write_plan", rollout)).ShouldBe("environment: Say which environment it goes to: UAT, PROD.");

        var person = Person.Says("environment", "UAT");
        await using var client = await Connect(factory, secret, person);
        var plan = await Call<PlanResponse>(client, "write_plan", rollout);
        plan.Plan.Title.ShouldContain("in UAT");
        var asked = person.Asked.ShouldHaveSingleItem();
        asked.Message.ShouldStartWith("Which environment does this release go to?");
        asked.RequestedSchema!.Properties["environment"].ShouldBeOfType<ElicitRequestParams.UntitledSingleSelectEnumSchema>().Enum.ShouldBe(["UAT", "PROD"]);

        // Named by the caller, nobody is asked; and declining writes nothing.
        (await Call<PlanResponse>(client, "write_plan", new { kind = "Rollout", rollout = new { releaseId = release.Id, target = "EveryCustomer", environment = "PROD" } }))
            .Plan.Title.ShouldContain("in PROD");
        person.Asked.Count.ShouldBe(1);
        await using var declining = await Connect(factory, secret, Person.Declines());
        (await Refused(declining, "write_plan", rollout)).ShouldBe("No environment was chosen, so no plan was written.");
        (await Call<PlanListResponse>(alone, "list_plans")).Plans.Count(x => x.Kind == PlanKind.Rollout).ShouldBe(2);
    }
}
