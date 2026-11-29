using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Server.Changes;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Writes;

/// <summary>
/// The server changing a real estate, with Power BI a stand-in. Most of this
/// is the promise of the narrow mode, ManagedOnly: PBI-Ops can make a
/// workspace of its own, work in it and remove it, and cannot touch anything
/// that was there before. The rest is what the owner's choice of mode opens
/// and closes.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ManagedWritesTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What a test starts from: the server, the owner signed in, the stand-in tenant, and the one customer that was there before.</summary>
    private sealed record Start(
        FleetServerFactory Factory, HttpClient Owner, FakeTenant Tenant, Guid ConnectionId, Guid AlderCustomer, FakeTenant.Workspace AlderWorkspace, Guid AlderReport);

    /// <param name="ceiling">What the server is started with. Null for nothing, so that each connection's owner decides.</param>
    private async Task<Start> Unlocked(string? ceiling = "ManagedOnly")
    {
        var tenant = new FakeTenant { AcceptedToken = FakeCredential.Jwt };
        var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
            WriteNetwork = tenant,
            Settings = ceiling is null ? [] : new() { ["Writes:Mode"] = ceiling },
        };

        var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The estate as an import would have left it: one capacity in scope, the naming rule confirmed, and one customer with a report.
        var alder = tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Alder") { CapacityId = Capacity });
        var statement = new ReportInfo(Guid.NewGuid(), "Statement", ReportKind.Paginated, null, null);
        alder.Reports[statement.Id] = ("Statement", "PaginatedReport", null);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.SingleAsync(Cancel);
        connection.SetScope([new CapacityInfo(Capacity, "capacity", "F64", "West Europe", "Active", 1)]);
        connection.ConfirmNamingRule(new NamingRule([new NamingPrefix("ACME-PROD-", "PROD")]));
        var customer = Customer.Create(connection.Id, "alder", "Alder", DateTimeOffset.UtcNow);
        var run = Guid.NewGuid();
        var workspace = Workspace.Create(connection.Id, new WorkspaceInfo(alder.Id, Capacity, alder.Name, "Active", [statement], [], []), run);
        workspace.AssignTo(customer.Id, "PROD");
        db.AddRange(customer, workspace, Report.Create(workspace.Id, statement, run));
        await db.SaveChangesAsync(Cancel);

        return new Start(factory, owner, tenant, connection.Id, customer.Id, alder, statement.Id);
    }

    private static async Task<PlanResponse> Write(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/plans", request, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

    private static async Task<PlanResponse> Stopped(HttpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{id}", Json, Cancel))!;
            if (plan.Plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    private static async Task<PlanResponse> Apply(HttpClient client, PlanResponse plan)
    {
        var started = await client.PostAsJsonAsync($"/api/plans/{plan.Plan.Id}/apply", new { confirm = plan.ConfirmationText }, Cancel);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(Cancel));
        return await Stopped(client, plan.Plan.Id);
    }

    /// <summary>The part of the receipt that is not reading: what was asked of Power BI that could change or produce something.</summary>
    private static async Task<List<string>> Asked(FleetServerFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var requests = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.AsNoTracking()
            .Where(x => x.Method != "GET" && x.Outcome == RequestOutcome.Sent).OrderBy(x => x.At).ToListAsync(Cancel);
        return [.. requests.Select(x => $"{x.Method} {x.Route}")];
    }

    /// <summary>Stands in for the import that follows a plan: the workspace PBI-Ops made, filed under its customer.</summary>
    private static async Task<Guid> Imported(Start start, Guid workspaceId, string workspaceName, string customer, ReportInfo? report = null)
    {
        await using var scope = start.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var run = Guid.NewGuid();
        var found = await db.Customers.SingleOrDefaultAsync(x => x.Key == customer.ToLowerInvariant(), Cancel);
        if (found is null)
        {
            found = Customer.Create(start.ConnectionId, customer.ToLowerInvariant(), customer, DateTimeOffset.UtcNow);
            var workspace = Workspace.Create(start.ConnectionId, new WorkspaceInfo(workspaceId, Capacity, workspaceName, "Active", [], [], []), run);
            workspace.AssignTo(found.Id, "PROD");
            db.AddRange(found, workspace);
        }

        if (report is not null) db.Add(Report.Create(workspaceId, report, run));
        await db.SaveChangesAsync(Cancel);
        return found.Id;
    }

    [Fact]
    public async Task A_customer_of_its_own_is_set_up_published_to_shown_and_removed_and_nothing_else_is_touched()
    {
        var start = await Unlocked();
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var tenant = start.Tenant;

        // The screens are told what is open and what is not.
        var list = (await owner.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;
        (list.Locked, list.LockReason, list.Limit).ShouldBe((false, null, RealWrites.OwnOnly));

        // 1. Onboard: a workspace, nothing on the gateway, nobody given access.
        var onboard = await Write(owner, new { kind = "Onboard", onboard = new { name = "Fleetcheck", withConnections = false, access = Array.Empty<string>() } });
        onboard.Steps.Select(x => x.Action).ShouldBe(["create-workspace"]);
        (onboard.Locked, onboard.Refusal, onboard.CanApply, onboard.Limit, onboard.ConfirmationText)
            .ShouldBe((false, null, true, RealWrites.OwnOnly, "ACME-PROD-Fleetcheck"));

        // The word to go is not enough in a real estate: the workspace has to be named.
        foreach (var body in new object[] { new { }, new { confirm = "ACME-PROD-Alder" }, new { confirm = "acme-prod-fleetcheck" } })
        {
            var unnamed = await owner.PostAsJsonAsync($"/api/plans/{onboard.Plan.Id}/apply", body, Cancel);
            unnamed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await unnamed.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("Type what this plan changes to go on.");
        }

        (await owner.PostAsync($"/api/plans/{onboard.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        tenant.Calls.ShouldBeEmpty();

        (await Apply(owner, onboard)).Plan.Status.ShouldBe(PlanStatus.Succeeded);

        var made = tenant.Workspaces.Values.Single(x => x.Name == "ACME-PROD-Fleetcheck");
        made.CapacityId.ShouldBe(Capacity);
        made.Users.ShouldBeEmpty();
        tenant.Datasources.ShouldBeEmpty();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var managed = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().ManagedWorkspaces.AsNoTracking().SingleAsync(Cancel);
            (managed.ConnectionId, managed.WorkspaceId, managed.Name).ShouldBe((start.ConnectionId, made.Id, "ACME-PROD-Fleetcheck"));
        }

        (await Asked(factory)).ShouldBe(["POST groups", "POST groups/{ws}/AssignToCapacity"]);

        // 2. A report of its own, rolled out to that customer alone.
        var customerId = await Imported(start, made.Id, made.Name, "Fleetcheck");
        var upload = new ByteArrayContent(Rdl) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        var uploaded = await owner.PostAsync("/api/releases?fileName=Fleet-Check.rdl&version=1", upload, Cancel);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancel));
        var release = (await uploaded.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;

        var rollout = await Write(owner, new { kind = "Rollout", customerId, rollout = new { releaseId = release.Id } });
        rollout.Steps.Select(x => (x.Action, x.CustomerName)).ShouldBe([("publish-item", "Fleetcheck")]);
        (rollout.Refusal, rollout.CanApply, rollout.ConfirmationText).ShouldBe((null, true, "ACME-PROD-Fleetcheck"));
        (await Apply(owner, rollout)).Plan.Status.ShouldBe(PlanStatus.Succeeded);

        tenant.Imports.ShouldHaveSingleItem().DisplayName.ShouldBe("Fleet-Check.rdl");
        var (reportId, published) = made.Reports.ShouldHaveSingleItem();
        published.Name.ShouldBe("Fleet-Check");
        await Imported(start, made.Id, made.Name, "Fleetcheck", new ReportInfo(reportId, "Fleet-Check", ReportKind.Paginated, null, null));

        // 3. A token and an export for the report PBI-Ops published; for the one that was there before, neither.
        var key = (await (await owner.PostAsJsonAsync("/api/keys", new { name = "The portal", scope = "Read" }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!;
        using var portal = factory.CreateClient();
        portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        (await portal.GetFromJsonAsync<HostStatusResponse>("/api/v1/status", Json, Cancel))!.ActionsLocked.ShouldBeFalse();

        var mine = $"/api/v1/customers/fleetcheck/reports/{reportId}";
        var token = await portal.PostAsJsonAsync($"{mine}/embed-token", new { }, Cancel);
        token.StatusCode.ShouldBe(HttpStatusCode.OK, await token.Content.ReadAsStringAsync(Cancel));
        tenant.TokenRequests.ShouldHaveSingleItem().ReportId.ShouldBe(reportId);

        var export = await portal.PostAsJsonAsync($"{mine}/exports", new { }, Cancel);
        export.StatusCode.ShouldBe(HttpStatusCode.Accepted, await export.Content.ReadAsStringAsync(Cancel));
        tenant.ExportRequests.ShouldHaveSingleItem().ReportId.ShouldBe(reportId);

        var theirs = $"/api/v1/customers/alder/reports/{start.AlderReport}";
        foreach (var refused in new[]
        {
            await portal.PostAsJsonAsync($"{theirs}/embed-token", new { }, Cancel),
            await portal.PostAsJsonAsync($"{theirs}/exports", new { }, Cancel),
            await portal.GetAsync($"{theirs}/exports/anything", Cancel),
            await portal.GetAsync($"{theirs}/exports/anything/file", Cancel),
        })
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Locked);
            (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Detail!
                .ShouldStartWith("Embed tokens and exports are unlocked only for workspaces PBI-Ops created.");
        }

        (tenant.TokenRequests.Count, tenant.ExportRequests.Count).ShouldBe((1, 1));

        // 4. Offboard: the workspace PBI-Ops made is deleted, and is no longer on record as one it may change.
        var offboard = await Write(owner, new { kind = "Offboard", customerId });
        offboard.Steps.Select(x => (x.Action, x.Destructive)).ShouldBe([("delete-workspace", true)]);
        (offboard.Refusal, offboard.ConfirmationText).ShouldBe((null, "ACME-PROD-Fleetcheck"));
        (await Apply(owner, offboard)).Plan.Status.ShouldBe(PlanStatus.Succeeded);

        tenant.Workspaces.Keys.ShouldBe([start.AlderWorkspace.Id]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<FleetDbContext>().ManagedWorkspaces.CountAsync(Cancel)).ShouldBe(0);
        }

        // Through all of it, the workspace that was there before was never named in a request, and it is as it was.
        tenant.Calls.ShouldNotContain(x => x.Path.Contains(start.AlderWorkspace.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        (start.AlderWorkspace.CapacityId, start.AlderWorkspace.Users.Count, start.AlderWorkspace.Reports.Count).ShouldBe((Capacity, 0, 1));

        // And everything that was asked of Power BI is on the receipt, by route.
        var asked = await Asked(factory);
        asked.ShouldContain("POST groups/{ws}/imports");
        asked.ShouldContain("DELETE groups/{ws}");
        asked.ShouldContain(x => x.Contains("GenerateToken"));
        asked.ShouldContain(x => x.Contains("ExportTo"));
    }

    [Fact]
    public async Task When_power_bi_refuses_or_cannot_answer_the_caller_is_told_why_and_not_given_a_server_error()
    {
        var start = await Unlocked();
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var tenant = start.Tenant;

        // A workspace PBI-Ops made, with a paginated report and an interactive one in it.
        var made = tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Fleetcheck") { CapacityId = Capacity });
        var paginated = new ReportInfo(Guid.NewGuid(), "Fleet-Check", ReportKind.Paginated, null, null);
        var interactive = new ReportInfo(Guid.NewGuid(), "Fleet-Chart", ReportKind.PowerBi, Guid.NewGuid(), null);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            db.Add(ManagedWorkspace.Create(start.ConnectionId, made.Id, made.Name, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(Cancel);
        }

        await Imported(start, made.Id, made.Name, "Fleetcheck", paginated);
        await Imported(start, made.Id, made.Name, "Fleetcheck", interactive);

        var key = (await (await owner.PostAsJsonAsync("/api/keys", new { name = "The portal", scope = "Read" }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!;
        using var portal = factory.CreateClient();
        portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);

        var report = $"/api/v1/customers/fleetcheck/reports/{paginated.Id}";
        var export = Uri.EscapeDataString(tenant.ExportId);
        tenant.ExportPolls = 0;

        // Each of the four routes that ask Power BI for something, with the request to Power BI that it makes last.
        var routes = new (string Asked, Func<Task<HttpResponseMessage>> Ask)[]
        {
            ("POST .*/GenerateToken$", () => portal.PostAsJsonAsync($"{report}/embed-token", new { }, Cancel)),
            ("POST .*/ExportTo$", () => portal.PostAsJsonAsync($"{report}/exports", new { }, Cancel)),
            ("GET .*/exports/.*(?<!/file)$", () => portal.GetAsync($"{report}/exports/{export}", Cancel)),
            ("GET .*/exports/.*/file$", () => portal.GetAsync($"{report}/exports/{export}/file", Cancel)),
        };

        foreach (var (asked, ask) in routes)
        {
            // Refused: the sentence that says so, as a 502.
            tenant.FailNext(asked, HttpStatusCode.Forbidden, """{"error":{"code":"PowerBINotAuthorizedException","message":"someone in a tenant may not"}}""");
            using var refused = await ask();
            refused.StatusCode.ShouldBe(HttpStatusCode.BadGateway, asked);
            var refusal = (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
            (refusal.Title, refusal.Detail).ShouldBe(("The identity PBI-Ops uses is not allowed to do this (403, PowerBINotAuthorizedException).", null), asked);
            refused.Headers.RetryAfter.ShouldBeNull();

            // Not able to answer: a 503, and no wait is made up.
            tenant.FailNext(asked, HttpStatusCode.ServiceUnavailable);
            using var down = await ask();
            down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, asked);
            var later = (await down.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
            (later.Title, later.Detail).ShouldBe(("Power BI did not answer properly (503).", "Try again in a little while."), asked);
            down.Headers.RetryAfter.ShouldBeNull();

            // Asked to slow down: the wait Power BI named is passed on.
            tenant.FailNext(asked, HttpStatusCode.TooManyRequests, retryAfter: 90);
            using var slow = await ask();
            slow.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, asked);
            (await slow.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("Power BI asked to slow down.", asked);
            slow.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromSeconds(90), asked);

            // And the route works again once Power BI does.
            using var fine = await ask();
            ((int)fine.StatusCode).ShouldBeInRange(200, 299, asked);
        }

        // A token for a paginated report that Power BI answers 400 to: on an Azure CLI sign-in the usual reason is said as well.
        const string invalid = """{"error":{"code":"InvalidRequest"}}""";
        tenant.FailNext("POST .*/GenerateToken$", HttpStatusCode.BadRequest, invalid);
        using var person = await portal.PostAsJsonAsync($"{report}/embed-token", new { }, Cancel);
        person.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        var why = (await person.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        (why.Title, why.Detail).ShouldBe((
            "Power BI refused this (400, InvalidRequest).",
            "Power BI issues embed tokens for paginated reports only to a service principal, and this connection signs in with the Azure CLI, which is usually a person."));

        // It is not said for an interactive report, nor for an export of the paginated one: the rule is about tokens for paginated reports.
        tenant.FailNext("POST .*/GenerateToken$", HttpStatusCode.BadRequest, invalid);
        using var chart = await portal.PostAsJsonAsync($"/api/v1/customers/fleetcheck/reports/{interactive.Id}/embed-token", new { }, Cancel);
        var plain = (await chart.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        (chart.StatusCode, plain.Title, plain.Detail).ShouldBe((HttpStatusCode.BadGateway, "Power BI refused this (400, InvalidRequest).", null));

        tenant.FailNext("POST .*/ExportTo$", HttpStatusCode.BadRequest, invalid);
        using var file = await portal.PostAsJsonAsync($"{report}/exports", new { }, Cancel);
        (file.StatusCode, (await file.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Detail).ShouldBe((HttpStatusCode.BadGateway, null));

        // The command line prints the same two sentences, and nothing of a server error.
        tenant.FailNext("POST .*/GenerateToken$", HttpStatusCode.BadRequest, invalid);
        var printed = new StringWriter();
        var environment = new Dictionary<string, string?> { ["PBIOPS_URL"] = "http://localhost/", ["PBIOPS_API_KEY"] = key.Secret };
        var shell = new PbiOps.Cli.CliHost(
            new StringWriter(), printed, new StringReader(""), name => environment.GetValueOrDefault(name),
            () => factory.Server.CreateHandler(), Path.GetTempPath(), (_, cancel) => Task.Delay(20, cancel));
        (await PbiOps.Cli.FleetCli.RunAsync(["embed-token", "fleetcheck", paginated.Id.ToString()], shell, Cancel)).ShouldBe(PbiOps.Cli.FleetCli.Failed);
        printed.ToString().Trim().ShouldBe(
            "Power BI refused this (400, InvalidRequest). Power BI issues embed tokens for paginated reports only to a service principal, "
            + "and this connection signs in with the Azure CLI, which is usually a person.");

        tenant.Failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_plan_that_reaches_anything_that_was_there_before_stays_locked_and_nothing_is_sent()
    {
        var start = await Unlocked();
        await using var factory = start.Factory;
        using var owner = start.Owner;

        var upload = new ByteArrayContent(Rdl) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        var release = (await (await owner.PostAsync("/api/releases?fileName=Statement.rdl&version=2", upload, Cancel)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;

        // Each of these acts in the workspace that was there before.
        var reaching = new[]
        {
            await Write(owner, new { kind = "Rollout", rollout = new { releaseId = release.Id, target = "EveryCustomer" } }),
            await Write(owner, new { kind = "Rollout", customerId = start.AlderCustomer, rollout = new { releaseId = release.Id } }),
            await Write(owner, new { kind = "Offboard", customerId = start.AlderCustomer }),
        };

        foreach (var plan in reaching)
        {
            // The connection is open; this plan is not.
            (plan.Locked, plan.CanApply, plan.CanContinue, plan.ConfirmationText, plan.CanDelete).ShouldBe((false, false, false, null, true));
            plan.Refusal.ShouldBe("This plan acts in a workspace PBI-Ops did not create: ACME-PROD-Alder. Changes are limited to workspaces PBI-Ops created.");

            foreach (var verb in new[] { "apply", "continue" })
            {
                var refused = await owner.PostAsJsonAsync($"/api/plans/{plan.Plan.Id}/{verb}", new { confirm = "ACME-PROD-Alder" }, Cancel);
                refused.StatusCode.ShouldBe(HttpStatusCode.Locked);
                var problem = (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
                (problem.Title, problem.Detail).ShouldBe(("This plan stays locked.", plan.Refusal));
            }
        }

        // A plan that needs the gateway stays locked too, and one forced into "running" behind the API's back is stopped by the runner.
        Guid onGateway, forced;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var gateway = ChangePlan.Create(
                start.ConnectionId, PlanKind.Onboard,
                new PlanDraft("Onboard Newco",
                [
                    new StepDraft(new CreateWorkspace("ACME-PROD-Newco", Capacity, "capacity"), null, "Newco"),
                    new StepDraft(new CreateConnection("ACME-PROD-Newco-Pg", "PostgreSql", Guid.NewGuid(), "gateway", "db;newco", "Basic"), null, "Newco"),
                ], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            var running = ChangePlan.Create(
                start.ConnectionId, PlanKind.Repair,
                new PlanDraft("Refresh a model", [new StepDraft(new RefreshModel(start.AlderWorkspace.Id, "ACME-PROD-Alder", Guid.NewGuid(), "Sales"), start.AlderCustomer, "Alder")], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            running.Start(DateTimeOffset.UtcNow);
            db.AddRange(gateway, running);
            await db.SaveChangesAsync(Cancel);
            (onGateway, forced) = (gateway.Id, running.Id);
        }

        var needsGateway = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{onGateway}", Json, Cancel))!;
        needsGateway.Refusal.ShouldStartWith("This plan creates, removes or uses connections on a gateway. That stays locked");
        needsGateway.CanApply.ShouldBeFalse();
        (await owner.PostAsJsonAsync($"/api/plans/{onGateway}/apply", new { confirm = "ACME-PROD-Newco" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Locked);

        var stopped = await Stopped(owner, forced);
        (stopped.Plan.Status, stopped.Plan.Done).ShouldBe((PlanStatus.Failed, 0));
        stopped.Plan.Detail.ShouldStartWith("This plan acts in a workspace PBI-Ops did not create: ACME-PROD-Alder.");
        stopped.Steps.ShouldAllBe(x => x.Status == ChangeStepStatus.Pending && x.Attempts == 0);

        // Nothing at all reached Power BI, and nothing was asked of it according to the receipt either.
        start.Tenant.Calls.ShouldBeEmpty();
        (await Asked(factory)).ShouldBeEmpty();
        start.Tenant.Workspaces.Keys.ShouldBe([start.AlderWorkspace.Id]);
    }

    [Fact]
    public async Task Where_the_owner_allows_it_a_plan_changes_a_workspace_that_was_there_before_and_the_owner_can_take_that_back()
    {
        var start = await Unlocked(ceiling: null);
        await using var factory = start.Factory;
        using var owner = start.Owner;

        // A new connection may change what is in scope. Nothing narrows it, and nothing has been sent yet.
        var connection = (await owner.GetFromJsonAsync<ConnectionStateResponse>("/api/connection", Json, Cancel))!.Connection!;
        (connection.Mode, connection.EffectiveMode, connection.ServerLimit).ShouldBe((ConnectionMode.ReadWrite, ConnectionMode.ReadWrite, null));
        var list = (await owner.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;
        (list.Locked, list.LockReason, list.Limit).ShouldBe((false, null, null));

        var upload = new ByteArrayContent(Rdl) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        var release = (await (await owner.PostAsync("/api/releases?fileName=Statement.rdl&version=2", upload, Cancel)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        object rollout = new { kind = "Rollout", customerId = start.AlderCustomer, rollout = new { releaseId = release.Id } };

        // The plan is open, and still asks whoever applies it to name what it changes.
        var plan = await Write(owner, rollout);
        (plan.Locked, plan.Refusal, plan.Limit, plan.CanApply, plan.ConfirmationText).ShouldBe((false, null, null, true, "ACME-PROD-Alder"));
        (await owner.PostAsJsonAsync($"/api/plans/{plan.Plan.Id}/apply", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        start.Tenant.Calls.ShouldBeEmpty();

        (await Apply(owner, plan)).Plan.Status.ShouldBe(PlanStatus.Succeeded);
        start.Tenant.Imports.ShouldHaveSingleItem().DisplayName.ShouldBe("Statement.rdl");
        (await Asked(factory)).ShouldBe(["POST groups/{ws}/imports"]);

        // A plan across several workspaces is confirmed by how many it changes.
        Guid several;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var two = ChangePlan.Create(
                start.ConnectionId, PlanKind.Onboard,
                new PlanDraft("Onboard two",
                [
                    new StepDraft(new CreateWorkspace("ACME-PROD-Birch", Capacity, "capacity"), null, "Birch"),
                    new StepDraft(new CreateWorkspace("ACME-PROD-Cedar", Capacity, "capacity"), null, "Cedar"),
                    new StepDraft(new CreateConnection("ACME-PROD-Birch-Pg", "PostgreSql", Guid.NewGuid(), "gateway", "db;birch", "Basic"), null, "Birch"),
                ], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            db.Add(two);
            await db.SaveChangesAsync(Cancel);
            several = two.Id;
        }

        // And it says which connections it will want a credential for when it is applied.
        var wide = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{several}", Json, Cancel))!;
        wide.ConfirmationText.ShouldBe("2 workspaces");
        wide.CredentialsFor.ShouldBe(["ACME-PROD-Birch-Pg"]);

        // Narrowed to its own workspaces, the same change is refused: Alder was there before.
        var sent = start.Tenant.Calls.Count;
        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ManagedOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var narrowed = await Write(owner, rollout);
        (narrowed.Locked, narrowed.CanApply, narrowed.Limit).ShouldBe((false, false, RealWrites.OwnOnly));
        narrowed.Refusal.ShouldStartWith("This plan acts in a workspace PBI-Ops did not create: ACME-PROD-Alder.");

        // Read-only, nothing is applied at all, and there is no writer to be had.
        var readOnly = (await (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadOnly" }, Cancel)).Content.ReadFromJsonAsync<ConnectionResponse>(Json, Cancel))!;
        (readOnly.Mode, readOnly.EffectiveMode).ShouldBe((ConnectionMode.ReadOnly, ConnectionMode.ReadOnly));
        var locked = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{narrowed.Plan.Id}", Json, Cancel))!;
        (locked.Locked, locked.CanApply).ShouldBe((true, false));
        locked.LockReason.ShouldBe(FleetWriterFactory.ReadOnlyReason);
        (await owner.PostAsJsonAsync($"/api/plans/{narrowed.Plan.Id}/apply", new { confirm = "ACME-PROD-Alder" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Locked);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().Connections.AsNoTracking().SingleAsync(Cancel);
            (await factory.Services.GetRequiredService<IFleetWriterFactory>().TryCreateAsync(stored, Cancel)).ShouldBeNull();
        }

        start.Tenant.Calls.Count.ShouldBe(sent);

        // The choice is the owner's, it must be one of the three, and it is on record.
        (await owner.PutAsJsonAsync("/api/connection/mode", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "Everything" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var stranger = factory.CreateClient();
        (await stranger.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadWrite" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().AuditEvents.AsNoTracking().Where(x => x.Action == "SetConnectionMode").ToListAsync(Cancel);
            audit.Where(x => x.Status == 200).Select(x => x.Actor).ShouldBe(["owner@example.com", "owner@example.com"]);
        }
    }

    [Fact]
    public async Task A_server_started_read_only_holds_every_connection_back_whatever_its_owner_chose()
    {
        var start = await Unlocked(ceiling: "Off");
        await using var factory = start.Factory;
        using var owner = start.Owner;

        var connection = (await owner.GetFromJsonAsync<ConnectionStateResponse>("/api/connection", Json, Cancel))!.Connection!;
        (connection.Mode, connection.EffectiveMode).ShouldBe((ConnectionMode.ReadWrite, ConnectionMode.ReadOnly));
        connection.ServerLimit.ShouldBe("This server was started with Writes__Mode=Off, which holds every connection to that.");

        var plan = await Write(owner, new { kind = "Onboard", onboard = new { name = "Fleetcheck", withConnections = false, access = Array.Empty<string>() } });
        (plan.Locked, plan.LockReason, plan.CanApply).ShouldBe((true, RealWrites.ServerOff, false));
        (await owner.PostAsJsonAsync($"/api/plans/{plan.Plan.Id}/apply", new { confirm = "ACME-PROD-Fleetcheck" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Locked);

        // Choosing more on the connection changes nothing while the server says no.
        (await owner.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadWrite" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!.Locked.ShouldBeTrue();
        start.Tenant.Calls.ShouldBeEmpty();
        (await Asked(factory)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Whoever_the_connection_signs_in_as_the_limit_is_the_same_and_the_scope_starts_empty()
    {
        var start = await Unlocked();
        await using var factory = start.Factory;
        using var owner = start.Owner;
        var real = factory.Services.GetRequiredService<RealWrites>();
        var now = DateTimeOffset.UtcNow;

        // The server was started limited to its own workspaces, so that is what every kind of identity gets.
        foreach (var connection in new[]
        {
            Connection.CreateAzureCli(Guid.NewGuid(), "someone@example.test", now),
            Connection.CreateServicePrincipal(Guid.NewGuid(), Guid.NewGuid(), null, now),
            Connection.CreateManagedIdentity(null, now),
        })
        {
            real.LockFor(connection, "read-only").ShouldBe(new ChangeLock(false, null, RealWrites.OwnOnly, Confirm: true));
        }

        // The scope handed to the write assembly holds no gateway and, to begin with, no workspace at all.
        (await real.ManagedAsync(start.ConnectionId, Cancel)).ShouldBeEmpty();
    }
}
