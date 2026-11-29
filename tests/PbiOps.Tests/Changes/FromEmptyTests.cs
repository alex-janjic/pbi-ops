using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Changes;

/// <summary>
/// Starting where there is nothing: a capacity with no workspace on it. Setup
/// must reach its end, and the first customer must be made from what the
/// operator states (a naming rule, a standard report, who gets access) instead
/// of from a fleet that is not there to copy.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FromEmptyTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");
    private static readonly NamingRuleDto Rule = new([new NamingPrefixDto("ACME-PROD-", "PROD")]);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<SyncRunResponse> WaitForImport(HttpClient client)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running } run) return run;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The import did not finish.");
    }

    /// <summary>Signed in, with only the demo's empty capacity in scope, and imported.</summary>
    private static async Task<(HttpClient Client, SyncRunResponse Import)> EmptyEstate(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Empty.Id } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        return (client, await WaitForImport(client));
    }

    private static async Task<ReleaseResponse> Upload(HttpClient client, string name)
    {
        var body = new ByteArrayContent(Rdl);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await client.PostAsync($"/api/releases?fileName={Uri.EscapeDataString(name + ".rdl")}", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
    }

    private static async Task<CatalogResponse> Catalog(HttpClient client) =>
        (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;

    private static Task<HttpResponseMessage> Rule_(HttpClient client, string name, bool? isStandard) =>
        client.PutAsJsonAsync("/api/catalog/decision", new { name, kind = "PaginatedReport", isStandard }, Cancel);

    private static async Task<PlanResponse> WaitUntilStopped(HttpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{id}", Json, Cancel))!;
            if (plan.Plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    [Fact]
    public async Task An_empty_capacity_can_be_put_in_scope_and_importing_it_succeeds_with_nothing_found()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var (client, import) = await EmptyEstate(factory);
        using var _ = client;

        var capacities = (await client.GetFromJsonAsync<List<CapacityResponse>>("/api/connection/capacities", Json, Cancel))!;
        capacities.Single(x => x.Id == DemoFleet.Empty.Id).ShouldSatisfyAllConditions(x => x.WorkspaceCount.ShouldBe(0), x => x.InScope.ShouldBeTrue());

        // Finding nothing is a result, not a failure, and no part of the import is skipped for it.
        import.Status.ShouldBe(SyncStatus.Succeeded);
        (import.Workspaces, import.Reports, import.SemanticModels, import.Removed).ShouldBe((0, 0, 0, 0));
        import.Steps.ShouldAllBe(x => x.Status == StepStatus.Succeeded && x.Count == 0);

        var estate = (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!;
        (estate.Workspaces, estate.Customers, estate.Gateways, estate.Connections, estate.NamingRuleConfirmed).ShouldBe((0, 0, 0, 0, false));
    }

    [Fact]
    public async Task With_nothing_to_read_a_pattern_from_the_naming_rule_is_written_by_hand_and_confirmed()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var (client, _) = await EmptyEstate(factory);
        using var __ = client;

        var before = (await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel))!;
        before.Confirmed.ShouldBeNull();
        (before.Proposed.Prefixes!.Count, before.Preview.Workspaces).ShouldBe((0, 0));

        // A rule that matches no workspace is still a rule: it names the ones to come.
        var confirmed = await client.PutAsJsonAsync("/api/customers/rule", Rule, Cancel);
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await confirmed.Content.ReadFromJsonAsync<NamingPreviewResponse>(Json, Cancel))!.Customers.ShouldBe(0);

        var after = (await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel))!;
        after.Confirmed!.Prefixes!.Select(x => (x.Text, x.Environment)).ShouldBe([("ACME-PROD-", "PROD")]);
        (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!.NamingRuleConfirmed.ShouldBeTrue();

        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;
        (options.NamingRuleConfirmed, options.Customers, options.StandardReports).ShouldBe((true, 0, 0));
        options.Prefixes.ShouldBe(["ACME-PROD-"]);
        options.Capacities.Select(x => x.Name).ShouldBe(["demo-empty"]);
        options.Grants.ShouldBeEmpty();
        options.Connections.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_report_nobody_has_is_standard_once_it_is_ruled_so_and_not_before()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var (client, _) = await EmptyEstate(factory);
        using var __ = client;
        await client.PutAsJsonAsync("/api/customers/rule", Rule, Cancel);

        // A ruling on a report that is not in the catalog does nothing: there is no file to give anyone.
        (await Rule_(client, "Monthly-Statement", true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Catalog(client)).Items.ShouldBeEmpty();

        await Upload(client, "Monthly-Statement");
        await Upload(client, "Trial-Listing");
        var catalog = await Catalog(client);
        catalog.Items.Select(x => (x.Name, x.UploadedOnly, x.IsStandard, x.Decided, x.Customers)).ShouldBe([
            ("Monthly-Statement", true, true, true, 0),
            // Uploading alone makes nothing standard.
            ("Trial-Listing", true, false, false, 0)]);
        (catalog.StandardItems, catalog.Customers, catalog.PopulatedCustomers).ShouldBe((1, 0, 0));

        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;
        (options.StandardReports, options.ReleasedReports).ShouldBe((1, 1));

        // Taking the ruling back takes it out of the standard set again, and it stays in the catalog.
        (await Rule_(client, "Monthly-Statement", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Catalog(client)).Items.Select(x => (x.Name, x.IsStandard, x.Decided)).ShouldBe([("Monthly-Statement", false, false), ("Trial-Listing", false, false)]);
    }

    [Fact]
    public async Task The_first_customer_is_made_from_what_the_operator_stated_and_is_found_by_the_next_import()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var (client, _) = await EmptyEstate(factory);
        using var __ = client;
        await client.PutAsJsonAsync("/api/customers/rule", Rule, Cancel);
        var release = await Upload(client, "Monthly-Statement");
        await Rule_(client, "Monthly-Statement", true);

        var group = Guid.Parse("11111111-2222-4333-8444-555555555555");
        var created = await client.PostAsJsonAsync("/api/plans", new
        {
            kind = "Onboard",
            onboard = new
            {
                name = "Contoso",
                addAccess = new object[]
                {
                    new { principal = "ada@contoso.example", kind = "User", role = "Admin" },
                    new { principal = group.ToString(), kind = "Group", role = "Viewer" },
                },
            },
        }, Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancel));
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;

        plan.Plan.Title.ShouldBe("Onboard Contoso");
        plan.Steps[0].Summary.ShouldBe("Create workspace ACME-PROD-Contoso on capacity demo-empty.");
        plan.Steps.Select(x => x.Action).ShouldBe(["create-workspace", "grant-access", "grant-access", "publish-item"]);
        plan.Steps.Where(x => x.Action == "grant-access").Select(x => x.Summary).ShouldAllBe(x => x.Contains("ada@contoso.example") || x.Contains(group.ToString()));
        plan.Steps[^1].Summary.ShouldContain("Monthly-Statement");
        plan.Steps[^1].Summary.ShouldContain(release.Version);
        // What a first customer cannot be given is said, not left out quietly.
        plan.Notes.ShouldHaveSingleItem().ShouldStartWith(
            "No connection is created: there is no customer yet to learn from how connections are made, and none was written down.");
        plan.CanApply.ShouldBeTrue();

        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var done = await WaitUntilStopped(client, plan.Plan.Id);
        done.Plan.Status.ShouldBe(PlanStatus.Succeeded, done.Plan.Detail);

        // The plan's own import finds the customer, by the rule that was written before any workspace existed.
        List<CustomerSummaryResponse> customers = [];
        for (var attempt = 0; attempt < 600 && customers.Count == 0; attempt++)
        {
            customers = (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;
            if (customers.Count == 0) await Task.Delay(100, Cancel);
        }

        var contoso = customers.ShouldHaveSingleItem();
        (contoso.Name, contoso.Workspaces, contoso.Reports).ShouldBe(("Contoso", 1, 1));
        contoso.Environments.ShouldBe(["PROD"]);

        // From here on there is a fleet to learn from: the report is held by a customer, and the access given is the usual one.
        var catalog = await Catalog(client);
        catalog.Items.Single(x => x.Name == "Monthly-Statement").ShouldSatisfyAllConditions(
            x => x.UploadedOnly.ShouldBeFalse(), x => x.IsStandard.ShouldBeTrue(), x => x.Customers.ShouldBe(1), x => x.Missing.ShouldBe(0));
        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;
        options.Customers.ShouldBe(1);
        options.Grants!.Select(x => (x.PrincipalId, x.Role)).Order().ShouldBe([(group.ToString(), "Viewer"), ("ada@contoso.example", "Admin")]);
    }

    [Fact]
    public async Task Where_workspaces_exist_that_are_nobodys_customers_a_rule_none_of_them_follows_can_still_be_confirmed()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        await client.PostAsync("/api/sync", null, Cancel);
        var import = await WaitForImport(client);

        // Someone starting fresh beside what is already there: the workspaces stay imported and belong to no customer.
        var confirmed = await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("FRESH-", null)]), Cancel);
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var preview = (await confirmed.Content.ReadFromJsonAsync<NamingPreviewResponse>(Json, Cancel))!;
        (preview.Customers, preview.Unmatched).ShouldBe((0, import.Workspaces));

        var estate = (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!;
        (estate.NamingRuleConfirmed, estate.Customers, estate.UnassignedWorkspaces).ShouldBe((true, 0, import.Workspaces));
        (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!.ShouldBeEmpty();

        // The first customer is named by the new rule, and none of what was there is touched by its plan.
        var created = await client.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Contoso", access = Array.Empty<string>() } }, Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancel));
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        plan.Steps.ShouldHaveSingleItem().Summary.ShouldBe("Create workspace FRESH-Contoso on capacity demo-uat.");
    }

    [Theory]
    [InlineData("", "User", "Admin", "Say who is given access, or remove the empty row.")]
    [InlineData("not an address", "User", "Admin", "\"not an address\" is not an email address. Give the address the user signs in with.")]
    [InlineData("Reporting Admins", "Group", "Admin", "Give the object ID of the group \"Reporting Admins\", a value like 11111111-2222-3333-4444-555555555555. Power BI does not take its name.")]
    [InlineData("ada@contoso.example", "User", "Owner", "Choose Admin, Member, Contributor or Viewer.")]
    public async Task Someone_named_for_access_in_a_way_power_bi_would_not_take_is_refused_when_the_plan_is_written(
        string principal, string kind, string role, string expected)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var (client, _) = await EmptyEstate(factory);
        using var __ = client;
        await client.PutAsJsonAsync("/api/customers/rule", Rule, Cancel);

        var response = await client.PostAsJsonAsync(
            "/api/plans", new { kind = "Onboard", onboard = new { name = "Contoso", addAccess = new[] { new { principal, kind, role } } } }, Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["addAccess"].ShouldBe([expected]);
    }
}
