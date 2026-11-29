using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Access;

[Collection(PostgresCollection.Name)]
public sealed class FleetWideApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> FleetClient(FleetServerFactory factory)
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

        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    [Theory]
    [InlineData("/api/fleet/connections")]
    [InlineData("/api/fleet/refresh")]
    [InlineData("/api/fleet/access")]
    public async Task Fleet_wide_views_need_a_signed_in_operator(string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync(path, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Connections_are_matched_to_customers_and_what_cannot_be_matched_is_counted()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var expected = DemoFleet.Connections(DemoFleet.Uat.Id).ToList();

        var view = await client.GetFromJsonAsync<FleetConnectionsResponse>("/api/fleet/connections", Json, Cancel);

        view!.Gateways.Select(x => (x.Name, x.Connections)).ShouldBe([("demo-gateway-uat", expected.Count)]);
        view.Connections.Count.ShouldBe(expected.Count);
        view.Connections.ShouldAllBe(x => x.Gateway == "demo-gateway-uat");

        // PostgreSql connections are known from the models that use them; ODBC ones only by their name.
        // A customer that was never fully set up has a PostgreSql connection and no models, so that one is matched by name too.
        view.Connections.Where(x => x.Type == "PostgreSql" && x.UsedByModels > 0).ShouldAllBe(x => x.MatchedBy == "lineage");
        view.Connections.Where(x => x.Type == "PostgreSql" && x.UsedByModels == 0).ShouldAllBe(x => x.MatchedBy == "name");
        view.Connections.Count(x => x.MatchedBy == "lineage").ShouldBeGreaterThan(40);
        view.Connections.Where(x => x.Type == "Odbc").ShouldAllBe(x => x.MatchedBy == "name" && x.UsedByModels == 0);
        view.Connections.ShouldAllBe(x => x.Customer != null && x.Name.Contains(x.Customer.Name));
        view.Unassigned.ShouldBe(0);

        // One demo customer has models but no PostgreSql connection: its models read from a data source nobody can see.
        var lineage = DemoFleet.ModelDatasources(DemoFleet.Uat.Id).ToList();
        var visible = expected.Select(x => x.Id).ToHashSet();
        var unseen = lineage.Where(x => !visible.Contains(x.DatasourceId)).ToList();
        unseen.ShouldNotBeEmpty("the demo fleet is built to include this case");
        view.UnseenDataSources.ShouldBe(unseen.Select(x => x.DatasourceId).Distinct().Count());
        view.ModelsOnUnseenDataSources.ShouldBe(unseen.Count);
    }

    [Fact]
    public async Task Refresh_totals_add_up_and_the_issues_are_the_models_that_need_a_look()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var models = DemoFleet.Workspaces(DemoFleet.Uat.Id).SelectMany(x => x.SemanticModels).ToList();
        var states = DemoFleet.RefreshStates(DemoFleet.Uat.Id).ToList();

        var view = await client.GetFromJsonAsync<FleetRefreshResponse>("/api/fleet/refresh", Json, Cancel);

        view!.RefreshWasRead.ShouldBeTrue();
        view.Models.ShouldBe(models.Count);
        // Whether a model refreshes is read from its refresh record, never from the "refreshable" flag.
        view.NoRecord.ShouldBe(models.Count - states.Count);
        (view.Completed + view.Failed + view.Other + view.NoRecord).ShouldBe(models.Count);
        view.Completed.ShouldBe(states.Count(x => x.LastStatus == "Completed"));
        view.Failed.ShouldBe(states.Count(x => x.LastStatus == "Failed"));
        view.ScheduleOff.ShouldBe(states.Count(x => x.ScheduleEnabled == false));

        view.Issues.Count(x => x.Issue == "failed").ShouldBe(view.Failed);
        view.Issues.ShouldAllBe(x => x.Customer != null && x.PortalUrl.StartsWith("https://app.powerbi.com/groups/"));
        view.Issues.ShouldAllBe(x => x.Issue == "failed" || x.Issue == "schedule-off");
        view.Issues.Select(x => x.Issue).ShouldBe(view.Issues.Select(x => x.Issue).OrderBy(x => x == "failed" ? 0 : 1), "failures come first");
    }

    [Fact]
    public async Task Access_finds_the_usual_grants_and_the_workspaces_that_differ()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var workspaces = DemoFleet.Workspaces(DemoFleet.Uat.Id).ToList();

        var view = await client.GetFromJsonAsync<FleetAccessResponse>("/api/fleet/access", Json, Cancel);

        view!.Workspaces.ShouldBe(workspaces.Count);
        view.Usual.Select(x => x.DisplayName).Order().ShouldBe(["Demo Operator", "PBI-Ops Demo Service", "Reporting Admins"]);
        view.Usual.ShouldAllBe(x => x.Workspaces == workspaces.Count && x.Role == "Admin");

        var withGuest = workspaces.Where(x => x.Access.Count > 3).Select(x => x.Name).Order().ToList();
        view.Exceptions.Select(x => x.Workspace).ShouldBe(withGuest);
        view.Exceptions.ShouldAllBe(x => x.Missing.Count == 0 && x.Extra.Single().DisplayName == "Guest Analyst");
    }

    [Fact]
    public async Task Before_anything_is_imported_every_view_is_empty_and_says_refresh_was_not_read()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);

        var connections = await client.GetFromJsonAsync<FleetConnectionsResponse>("/api/fleet/connections", Json, Cancel);
        var refresh = await client.GetFromJsonAsync<FleetRefreshResponse>("/api/fleet/refresh", Json, Cancel);
        var access = await client.GetFromJsonAsync<FleetAccessResponse>("/api/fleet/access", Json, Cancel);

        (connections!.Gateways.Count, connections.Connections.Count, connections.UnseenDataSources).ShouldBe((0, 0, 0));
        (refresh!.Models, refresh.RefreshWasRead, refresh.Issues.Count).ShouldBe((0, false, 0));
        (access!.Workspaces, access.Usual.Count, access.Exceptions.Count).ShouldBe((0, 0, 0));
    }
}
