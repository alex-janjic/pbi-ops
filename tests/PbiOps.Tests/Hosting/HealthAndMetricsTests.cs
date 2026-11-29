using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Hosting;

[Collection(PostgresCollection.Name)]
public sealed class HealthAndMetricsTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task Import(HttpClient client)
    {
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        (await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel))
            .EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Alive_and_ready_are_answered_without_a_sign_in_and_say_no_more_than_whether()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live", Cancel);
        live.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await live.Content.ReadFromJsonAsync<JsonObject>(Cancel))!["status"]!.GetValue<string>().ShouldBe("ok");

        var ready = await client.GetAsync("/health/ready", Cancel);
        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = (await ready.Content.ReadFromJsonAsync<JsonObject>(Cancel))!;
        body["checks"]!["database"]!["status"]!.GetValue<string>().ShouldBe("ok");
        ready.Headers.CacheControl!.NoStore.ShouldBeTrue();

        // Metrics are off unless asked for: the address is the admin UI's like any other it does not know.
        (await client.GetStringAsync("/metrics", Cancel)).ShouldNotContain("pbiops_info");
    }

    [Fact]
    public async Task Metrics_count_the_fleet_and_the_requests_to_Microsoft_and_never_name_a_customer()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Settings = { ["Metrics:Enabled"] = "true" } };
        using var client = factory.CreateClient();
        await Import(client);

        using var anonymous = factory.CreateClient();
        var response = await anonymous.GetAsync("/metrics", Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        var text = await response.Content.ReadAsStringAsync(Cancel);

        var workspaces = DemoFleet.Workspaces(DemoFleet.Uat.Id).Count();
        text.ShouldContain($"pbiops_estate_items{{kind=\"workspaces\"}} {workspaces}");
        text.ShouldContain($"pbiops_estate_items{{kind=\"customers\"}} {DemoFleet.UatCustomerCount}");
        text.ShouldContain("pbiops_last_import_status{status=\"succeeded\"} 1");
        text.ShouldContain("pbiops_microsoft_budget_per_hour{route=\"admin/groups\"} 20");
        text.ShouldContain("pbiops_findings_open{severity=\"critical\"}");
        text.ShouldContain("pbiops_customers_by_freshness{status=\"stale\"}");
        text.ShouldContain("pbiops_usage_days_read ");
        text.ShouldContain("pbiops_subscriptions{state=\"owner_without_access\"}");
        text.ShouldContain("pbiops_metrics_read_failed 0");
        text.ShouldContain("pbiops_info{version=");

        // Counts only: no customer, workspace or report is named.
        foreach (var name in DemoFleet.Workspaces(DemoFleet.Uat.Id).Select(x => x.Name).Take(20)) text.ShouldNotContain(name);
        foreach (var name in DemoFleet.Customers.Take(60)) text.ShouldNotContain(name, Case.Insensitive);
    }

    [Fact]
    public async Task With_a_token_only_a_scrape_that_sends_it_is_answered()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            Settings = { ["Metrics:Enabled"] = "true", ["Metrics:Token"] = "scrape-secret" },
        };
        using var client = factory.CreateClient();

        (await client.GetAsync("/metrics", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var wrong = new HttpRequestMessage(HttpMethod.Get, "/metrics") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "guess") } };
        (await client.SendAsync(wrong, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var right = new HttpRequestMessage(HttpMethod.Get, "/metrics") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "scrape-secret") } };
        (await client.SendAsync(right, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
