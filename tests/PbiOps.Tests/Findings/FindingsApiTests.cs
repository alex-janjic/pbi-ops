using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Findings;

[Collection(PostgresCollection.Name)]
public sealed class FindingsApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> FleetClient(FleetServerFactory factory, bool confirmCustomers = true)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        if (confirmCustomers)
        {
            await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        }

        return client;
    }

    private static async Task<FindingsResponse> Findings(HttpClient client) =>
        (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!;

    private static async Task<List<CustomerSummaryResponse>> Customers(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;

    private static Task<HttpResponseMessage> Dismiss(HttpClient client, string? key, bool? dismissed) =>
        client.PutAsJsonAsync("/api/findings/dismissal", new { key, dismissed }, Cancel);

    [Theory]
    [InlineData("GET", "/api/findings")]
    [InlineData("PUT", "/api/findings/dismissal")]
    public async Task Findings_need_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "PUT") request.Content = JsonContent.Create(new { key = "refresh-failed:x", dismissed = true });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_list_adds_up_and_is_sorted_worst_first()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);

        var findings = await Findings(client);

        findings.Findings.ShouldNotBeEmpty();
        findings.Findings.Select(x => x.Key).ShouldBeUnique();
        findings.Findings.ShouldAllBe(x => x.DismissedAt == null && x.Text.Length > 0 && x.Title == FindingRules.Titles[x.Rule]);
        (findings.Critical + findings.Warning + findings.Info, findings.Dismissed).ShouldBe((findings.Findings.Count, 0));
        findings.Critical.ShouldBe(findings.Findings.Count(x => x.Severity == FindingSeverity.Critical));
        findings.Findings.Select(x => x.Severity).ShouldBe(findings.Findings.Select(x => x.Severity).Order());

        findings.Rules.Select(x => x.Rule).Order().ShouldBe(findings.Findings.Select(x => x.Rule).Distinct().Order());
        findings.Rules.Sum(x => x.Open).ShouldBe(findings.Findings.Count);
        findings.Rules.ShouldAllBe(x => x.Severity == FindingRules.Severities[x.Rule]);

        // Things with a page in Power BI link to it; a customer is not a thing in Power BI.
        findings.Findings.Where(x => x.SubjectType is "model" or "workspace").ShouldAllBe(x => x.PortalUrl!.StartsWith("https://app.powerbi.com/groups/"));
        findings.Findings.Where(x => x.SubjectType is "customer" or "fleet").ShouldAllBe(x => x.PortalUrl == null);
        findings.Findings.Where(x => x.Rule == FindingRules.RefreshFailed).ShouldAllBe(x => x.Customer != null && x.SubjectType == "model");
    }

    [Fact]
    public async Task A_customers_health_is_exactly_the_roll_up_of_its_open_findings()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);

        var findings = (await Findings(client)).Findings.Where(x => x.Customer != null).ToLookup(x => x.Customer!.Id);
        var customers = await Customers(client);

        customers.Count.ShouldBe(DemoFleet.UatCustomerCount);
        foreach (var customer in customers)
        {
            var counted = findings[customer.Id].Where(x => x.Severity != FindingSeverity.Info).ToList();
            var expected = counted.Any(x => x.Severity == FindingSeverity.Critical) ? HealthStatus.Unhealthy
                : counted.Count > 0 ? HealthStatus.Warning : HealthStatus.Healthy;

            customer.Status.ShouldBe(expected, customer.Name);
            customer.Reasons.Select(x => x.Code).Order().ShouldBe(counted.Select(x => x.Rule).Distinct().Order(), customer.Name);
        }

        // The demo fleet has all three, or this test proves little.
        customers.Select(x => x.Status).Distinct().Order().ShouldBe([HealthStatus.Healthy, HealthStatus.Warning, HealthStatus.Unhealthy]);
    }

    [Fact]
    public async Task Dismissing_a_customers_findings_makes_it_healthy_and_restoring_one_undoes_that()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var before = await Findings(client);
        var customer = (await Customers(client)).First(x => x.Status == HealthStatus.Unhealthy);
        var theirs = before.Findings.Where(x => x.Customer?.Id == customer.Id && x.Severity != FindingSeverity.Info).ToList();

        foreach (var finding in theirs) (await Dismiss(client, finding.Key, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Dismiss(client, theirs[0].Key, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var after = await Findings(client);
        after.Dismissed.ShouldBe(theirs.Count);
        after.Findings.Count.ShouldBe(before.Findings.Count);
        (after.Critical + after.Warning + after.Info).ShouldBe(before.Findings.Count - theirs.Count);
        after.Findings.Where(x => x.DismissedAt != null).Select(x => x.Key).Order().ShouldBe(theirs.Select(x => x.Key).Order());
        // Dismissed findings stay on the list, after the open ones.
        after.Findings.TakeLast(theirs.Count).ShouldAllBe(x => x.DismissedAt != null);

        var healthy = (await Customers(client)).Single(x => x.Id == customer.Id);
        (healthy.Status, healthy.Reasons.Count).ShouldBe((HealthStatus.Healthy, 0));
        var page = await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{customer.Id}", Json, Cancel);
        page!.Customer.Status.ShouldBe(HealthStatus.Healthy);
        // What is true stays visible: dismissing a failed refresh does not hide the failure itself.
        healthy.FailedRefreshes.ShouldBe(customer.FailedRefreshes);

        var critical = theirs.First(x => x.Severity == FindingSeverity.Critical);
        (await Dismiss(client, critical.Key, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Dismiss(client, critical.Key, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Customers(client)).Single(x => x.Id == customer.Id).Status.ShouldBe(HealthStatus.Unhealthy);
        (await Findings(client)).Dismissed.ShouldBe(theirs.Count - 1);
    }

    [Fact]
    public async Task Only_a_finding_on_the_list_can_be_dismissed()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);

        (await Dismiss(client, $"refresh-failed:{Guid.NewGuid()}", true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Dismiss(client, $"refresh-failed:{Guid.NewGuid()}", false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Dismiss(client, "", true)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Dismiss(client, new string('x', 201), true)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Dismiss(client, "refresh-failed:x", null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Findings(client)).Dismissed.ShouldBe(0);
    }

    [Fact]
    public async Task Before_customers_are_confirmed_nothing_is_reported_as_unmatched()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory, confirmCustomers: false);

        var findings = await Findings(client);

        findings.Findings.ShouldNotContain(x => x.Rule == FindingRules.WorkspaceUnmatched || x.Rule == FindingRules.ConnectionWithoutCustomer);
        findings.Findings.ShouldAllBe(x => x.Customer == null);
    }

    [Fact]
    public async Task Before_anything_is_imported_there_are_no_findings()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);

        var findings = await Findings(client);

        (findings.Findings.Count, findings.Rules.Count, findings.Critical, findings.Warning, findings.Info, findings.Dismissed).ShouldBe((0, 0, 0, 0, 0, 0));
        (await Dismiss(client, "refresh-failed:x", true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
