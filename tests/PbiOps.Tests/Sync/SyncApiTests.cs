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

namespace PbiOps.Tests.Sync;

[Collection(PostgresCollection.Name)]
public sealed class SyncApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> SignedInClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync(
            "/api/setup/owner",
            new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return client;
    }

    private static async Task ConnectDemo(HttpClient client, params Guid[] scope)
    {
        (await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        if (scope.Length > 0)
        {
            (await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = scope }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    private static async Task<SyncRunResponse> WaitForImport(HttpClient client)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running } run) return run;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The import did not finish.");
    }

    [Theory]
    [InlineData("POST", "/api/sync")]
    [InlineData("GET", "/api/sync/latest")]
    [InlineData("GET", "/api/estate")]
    [InlineData("GET", "/api/estate/workspaces")]
    public async Task Import_and_estate_need_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_import_needs_a_connection_and_a_scope()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await ConnectDemo(client);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel))!.Run.ShouldBeNull();
    }

    [Fact]
    public async Task Starting_an_import_returns_at_once_and_the_estate_fills_in()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await ConnectDemo(client, DemoFleet.Uat.Id);
        var expected = DemoFleet.Workspaces(DemoFleet.Uat.Id).ToList();

        var started = await client.PostAsync("/api/sync", null, Cancel);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var run = await WaitForImport(client);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Workspaces.ShouldBe(expected.Count);
        run.Error.ShouldBeNull();

        var summary = await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel);
        summary!.Workspaces.ShouldBe(expected.Count);
        summary.Reports.ShouldBe(expected.Sum(x => x.Reports.Count));
        summary.PaginatedReports.ShouldBe(expected.Sum(x => x.Reports.Count(r => r.Kind == Core.Fleet.ReportKind.Paginated)));
        summary.SemanticModels.ShouldBe(expected.Sum(x => x.SemanticModels.Count));
        summary.LastImportedAt.ShouldNotBeNull();

        var cells = await client.GetFromJsonAsync<List<WorkspaceCellResponse>>("/api/estate/workspaces", Json, Cancel);
        cells!.Count.ShouldBe(expected.Count);
        cells.Select(x => x.Name).ShouldBe(expected.Select(x => x.Name).Order(StringComparer.Ordinal), ignoreOrder: true);
        var sample = expected.First(x => x.Reports.Count > 0);
        cells.Single(x => x.Id == sample.Id).Reports.ShouldBe(sample.Reports.Count);
    }

    [Fact]
    public async Task An_empty_estate_reports_zeroes_not_errors()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var summary = await client.GetFromJsonAsync<EstateSummaryResponse>("/api/estate", Json, Cancel);

        (summary!.Workspaces, summary.Reports, summary.SemanticModels, summary.LastImportedAt).ShouldBe((0, 0, 0, null));
        (await client.GetFromJsonAsync<List<WorkspaceCellResponse>>("/api/estate/workspaces", Json, Cancel))!.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_import_cut_off_by_a_restart_is_marked_failed_when_the_server_comes_back()
    {
        var database = await postgres.CreateDatabaseAsync();
        Guid runId;

        await using (var first = new FleetServerFactory(database))
        {
            using var client = await SignedInClient(first);
            await ConnectDemo(client, DemoFleet.Uat.Id);
            await using var scope = first.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            // A run that was started and never finished, as after a crash.
            var run = SyncRun.Start((await db.Connections.SingleAsync(Cancel)).Id, DateTimeOffset.UtcNow);
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(Cancel);
            runId = run.Id;
        }

        await using var second = new FleetServerFactory(database);
        _ = second.Services;
        await using var after = second.Services.CreateAsyncScope();
        var stored = await after.ServiceProvider.GetRequiredService<FleetDbContext>().SyncRuns.SingleAsync(x => x.Id == runId, Cancel);

        stored.Status.ShouldBe(SyncStatus.Failed);
        stored.Error!.ShouldContain("server stopped");
    }
}
