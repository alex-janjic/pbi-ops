using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Estate;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Customers;

[Collection(PostgresCollection.Name)]
public sealed class CustomerApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly List<string> UatNames = [.. DemoFleet.Workspaces(DemoFleet.Uat.Id).Select(x => x.Name)];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> ImportedClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        await Import(client);
        return client;
    }

    private static async Task Import(HttpClient client)
    {
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) return;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException();
    }

    private static NamingRuleDto UatRule => new([new NamingPrefixDto("UAT_", "UAT")]);

    [Theory]
    [InlineData("GET", "/api/customers/rule")]
    [InlineData("POST", "/api/customers/preview")]
    [InlineData("PUT", "/api/customers/rule")]
    public async Task Customer_endpoints_need_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET") request.Content = JsonContent.Create(UatRule);

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task After_an_import_a_rule_is_proposed_and_nothing_is_assigned_yet()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var state = await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel);

        state!.Confirmed.ShouldBeNull();
        state.Proposed.Prefixes!.Select(x => (x.Text, x.Environment)).ShouldBe([("UAT_", "UAT")]);
        state.Preview.Workspaces.ShouldBe(UatNames.Count);
        state.Preview.Customers.ShouldBe(DemoFleet.UatCustomerCount);
        state.Preview.Unmatched.ShouldBe(0);
        state.Preview.Sample.ShouldNotBeEmpty();

        var summary = await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel);
        (summary!.Customers, summary.NamingRuleConfirmed, summary.UnassignedWorkspaces).ShouldBe((0, false, 0));
    }

    [Fact]
    public async Task A_preview_shows_what_an_edited_rule_would_do_and_stores_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var response = await client.PostAsJsonAsync("/api/customers/preview", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        var preview = await response.Content.ReadFromJsonAsync<NamingPreviewResponse>(Json, Cancel);

        preview!.Customers.ShouldBe(UatNames.Count);

        var wrong = await (await client.PostAsJsonAsync("/api/customers/preview", new NamingRuleDto([new NamingPrefixDto("NOPE-", null)]), Cancel))
            .Content.ReadFromJsonAsync<NamingPreviewResponse>(Json, Cancel);
        (wrong!.Customers, wrong.Unmatched).ShouldBe((0, UatNames.Count));
        wrong.UnmatchedNames.Count.ShouldBe(20);

        (await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel))!.Confirmed.ShouldBeNull();
    }

    [Fact]
    public async Task Confirming_a_rule_creates_the_customers_and_assigns_every_workspace()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        (await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var state = await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel);
        state!.Confirmed!.Prefixes!.Select(x => x.Text).ShouldBe(["UAT_"]);

        var summary = await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel);
        (summary!.Customers, summary.NamingRuleConfirmed, summary.UnassignedWorkspaces).ShouldBe((DemoFleet.UatCustomerCount, true, 0));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        (await db.Workspaces.CountAsync(x => x.CustomerId == null, Cancel)).ShouldBe(0);
        (await db.Workspaces.Select(x => x.Environment).Distinct().ToListAsync(Cancel)).ShouldBe(["UAT"]);
        var first = DemoFleet.Customers[0];
        (await db.Customers.SingleAsync(x => x.Key == first.ToLowerInvariant(), Cancel)).DisplayName.ShouldBe(first);
    }

    [Fact]
    public async Task Confirming_again_and_importing_again_change_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var before = await db.Customers.AsNoTracking().OrderBy(x => x.Key).Select(x => new { x.Id, x.Key, x.DisplayName }).ToListAsync(Cancel);

        await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel);
        await Import(client);

        (await db.Customers.AsNoTracking().OrderBy(x => x.Key).Select(x => new { x.Id, x.Key, x.DisplayName }).ToListAsync(Cancel)).ShouldBe(before);
        (await db.Workspaces.AsNoTracking().CountAsync(x => x.CustomerId == null, Cancel)).ShouldBe(0);
    }

    [Fact]
    public async Task Changing_the_rule_reassigns_workspaces_and_drops_customers_that_no_longer_exist()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!.Customers.ShouldBe(UatNames.Count);

        await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel);

        (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!.Customers.ShouldBe(DemoFleet.UatCustomerCount);
    }

    [Fact]
    public async Task Workspaces_that_do_not_follow_the_rule_are_left_unassigned_and_counted()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        var only = DemoFleet.Customers[0];

        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto($"UAT_{only[..3]}", "UAT")]), Cancel);

        var summary = await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel);
        summary!.UnassignedWorkspaces.ShouldBeGreaterThan(0);
        (summary.UnassignedWorkspaces + UatNames.Count(x => x.StartsWith($"UAT_{only[..3]}"))).ShouldBe(UatNames.Count);
    }

    /* ----------------------------- Fleet and customer pages ----------------------------- */

    [Fact]
    public async Task The_fleet_lists_every_customer_with_totals_and_a_health_that_has_reasons()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel);

        var customers = await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel);

        customers!.Count.ShouldBe(DemoFleet.UatCustomerCount);
        customers.Select(x => x.Name).ShouldBe(customers.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase));
        customers.ShouldAllBe(x => x.Environments.SequenceEqual(new[] { "UAT" }));
        customers.Sum(x => x.Workspaces).ShouldBe(UatNames.Count);
        var expected = DemoFleet.Workspaces(DemoFleet.Uat.Id).ToList();
        customers.Sum(x => x.Reports).ShouldBe(expected.Sum(x => x.Reports.Count));
        customers.Sum(x => x.SemanticModels).ShouldBe(expected.Sum(x => x.SemanticModels.Count));
        customers.Sum(x => x.FailedRefreshes).ShouldBe(DemoFleet.RefreshStates(DemoFleet.Uat.Id).Count(x => x.LastStatus == "Failed"));

        // A status other than healthy always says why, and healthy never carries a reason.
        customers.Where(x => x.Status != Core.Customers.HealthStatus.Healthy).ShouldAllBe(x => x.Reasons.Count > 0);
        customers.Where(x => x.Status == Core.Customers.HealthStatus.Healthy).ShouldAllBe(x => x.Reasons.Count == 0);
        customers.ShouldContain(x => x.Status == Core.Customers.HealthStatus.Healthy);
        customers.Where(x => x.FailedRefreshes > 0).ShouldAllBe(x => x.Status == Core.Customers.HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task A_customer_page_shows_its_workspaces_reports_models_connections_and_access_with_portal_links()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        await client.PutAsJsonAsync("/api/customers/rule", UatRule, Cancel);
        var customers = await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel);
        var customer = customers!.First(x => x.Reports > 0);

        var detail = await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{customer.Id}", Json, Cancel);

        detail!.Customer.ShouldBeEquivalentTo(customer);
        detail.Workspaces.ShouldHaveSingleItem();
        detail.Workspaces.ShouldAllBe(x => x.PortalUrl == $"https://app.powerbi.com/groups/{x.Id}");
        detail.Reports.Count.ShouldBe(customer.Reports);
        detail.Reports.Where(x => x.Kind == Core.Fleet.ReportKind.Paginated).ShouldAllBe(x => x.PortalUrl.Contains("/rdlreports/"));
        detail.Reports.Where(x => x.Kind == Core.Fleet.ReportKind.PowerBi).ShouldAllBe(x => x.PortalUrl.Contains("/reports/"));
        detail.SemanticModels.Count.ShouldBe(customer.SemanticModels);
        detail.SemanticModels.ShouldAllBe(x => x.DataSource != null && x.DataSource.StartsWith("Sql"));

        // The SQL Server connection is known from lineage; the ODBC one only by its name.
        detail.Connections.Select(x => x.MatchedBy).Order().ShouldBe(["lineage", "name"]);
        detail.Connections.ShouldAllBe(x => x.Name.Contains(customer.Name));
        detail.Access.Count.ShouldBeGreaterThanOrEqualTo(3, "three admins on the workspace");
    }

    [Fact]
    public async Task An_unknown_customer_is_a_404()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        (await client.GetAsync($"/api/customers/{Guid.NewGuid()}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!.ShouldBeEmpty("no rule is confirmed yet");
    }

    [Theory]
    [InlineData("{\"prefixes\":[{\"text\":\"\"}]}")]
    [InlineData("{\"prefixes\":[{\"text\":\"   \"}]}")]
    public async Task A_rule_with_empty_parts_is_refused(string body)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var response = await client.PutAsync("/api/customers/rule", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetFromJsonAsync<NamingRuleStateResponse>("/api/customers/rule", Json, Cancel))!.Confirmed.ShouldBeNull();
    }

    [Fact]
    public async Task An_empty_rule_is_allowed_and_makes_every_workspace_a_customer()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        (await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([]), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel))!.Customers.ShouldBe(UatNames.Count);
    }
}
