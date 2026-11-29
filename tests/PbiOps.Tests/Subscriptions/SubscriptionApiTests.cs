using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Subscriptions;

[Collection(PostgresCollection.Name)]
public sealed class SubscriptionApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Subscriptions_need_a_signed_in_operator()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync("/api/subscriptions", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task After_an_import_every_subscription_on_the_fleets_reports_is_listed_with_its_customer_owner_and_state()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);

        // Before any import nothing has been read, and the list says so by being empty.
        var before = (await client.GetFromJsonAsync<FleetSubscriptionsResponse>("/api/subscriptions", Json, Cancel))!;
        (before.People, before.PeopleRead, before.LastReadAt, before.Subscriptions.Count).ShouldBe((0, 0, null, 0));

        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        (await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel))
            .EnsureSuccessStatusCode();

        var workspaces = DemoFleet.Workspaces(DemoFleet.Uat.Id).ToList();
        var people = workspaces.SelectMany(x => x.Access).Where(x => x.Kind == PrincipalKind.User && x.GraphId is not null).Select(x => x.GraphId!.Value).Distinct().ToList();
        var expected = people.SelectMany(x => DemoFleet.Subscriptions(workspaces, x)).ToList();

        var read = (await client.GetFromJsonAsync<FleetSubscriptionsResponse>("/api/subscriptions", Json, Cancel))!;

        read.ShouldSatisfyAllConditions(
            x => x.People.ShouldBe(people.Count),
            x => x.PeopleRead.ShouldBe(people.Count),
            x => x.LastReadAt.ShouldNotBeNull(),
            x => x.EndingSoonDays.ShouldBe(SubscriptionRules.EndingSoonDays));
        read.Subscriptions.Select(x => x.Id).Order().ShouldBe(expected.Select(x => x.Id).Order());

        // Each names what it sends, for whom, who set it up, and links to the report in Power BI, where it is managed.
        var operatorOwned = read.Subscriptions.Where(x => x.Owner == "Demo Operator").ToList();
        operatorOwned.ShouldNotBeEmpty();
        operatorOwned.ShouldAllBe(x => x.OwnerHasAccess && x.Customer != null && x.Workspace.StartsWith("UAT_")
            && x.PortalUrl.Contains("/rdlreports/" + x.ReportId) && x.ReportKind == ReportKind.Paginated);
        read.Subscriptions.ShouldAllBe(x => x.State == SubscriptionRules.StateOf(x.Enabled, x.EndsAt, x.OwnerHasAccess, DateTimeOffset.UtcNow));
    }
}
