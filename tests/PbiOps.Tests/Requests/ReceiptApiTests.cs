using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Requests;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Requests;

[Collection(PostgresCollection.Name)]
public sealed class ReceiptApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly DateTimeOffset Noon = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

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

    private static MicrosoftRequest Line(int minute, string method, string route, RequestOutcome outcome, int? status = 200, string? reason = null) =>
        MicrosoftRequest.Create(Noon.AddMinutes(minute), method, "api.powerbi.com", route, outcome, status, 40, null, "id", reason);

    private static async Task Seed(FleetServerFactory factory, params MicrosoftRequest[] lines)
    {
        var ledger = factory.Services.GetRequiredService<IRequestLedger>();
        foreach (var line in lines) await ledger.RecordAsync(line, Cancel);
    }

    [Theory]
    [InlineData("/api/requests")]
    [InlineData("/api/sync/runs")]
    public async Task The_receipt_and_the_import_history_need_a_signed_in_operator(string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync(path, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_empty_receipt_is_all_zeroes()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var receipt = await client.GetFromJsonAsync<ReceiptResponse>("/api/requests", Json, Cancel);

        receipt!.Items.ShouldBeEmpty();
        receipt.Summary.ShouldBe(new ReceiptSummaryResponse(0, 0, 0, 0, 0, 0, 0, null, null));
    }

    [Fact]
    public async Task The_summary_counts_what_was_sent_and_singles_out_anything_that_was_not_a_get()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Seed(factory,
            Line(1, "GET", "capacities", RequestOutcome.Sent),
            Line(2, "GET", "admin/groups", RequestOutcome.Sent),
            Line(3, "POST", RequestEndpoints.ScannerRoute, RequestOutcome.Sent, 202),
            Line(4, "DELETE", "v1.0/myorg/groups/{id}", RequestOutcome.Refused, null, "This route is not on the allow-list."),
            Line(5, "GET", "admin/groups", RequestOutcome.OverBudget, null),
            Line(6, "GET", "capacities", RequestOutcome.Failed, null),
            Line(7, "GET", "capacities", RequestOutcome.Replayed));

        var receipt = await client.GetFromJsonAsync<ReceiptResponse>("/api/requests", Json, Cancel);

        receipt!.Summary.Sent.ShouldBe(3);
        receipt.Summary.SentNotGet.ShouldBe(1);
        receipt.Summary.SentNotGetOtherThanScanner.ShouldBe(0);
        (receipt.Summary.Refused, receipt.Summary.OverBudget, receipt.Summary.Failed, receipt.Summary.Replayed).ShouldBe((1, 1, 1, 1));
        receipt.Summary.FirstAt.ShouldBe(Noon.AddMinutes(1));
        receipt.Summary.LastAt.ShouldBe(Noon.AddMinutes(7));
        receipt.Items.Select(x => x.At).ShouldBe(receipt.Items.Select(x => x.At).OrderDescending(), "newest first");
        receipt.Items.Single(x => x.Outcome == RequestOutcome.Refused).Reason.ShouldBe("This route is not on the allow-list.");
    }

    [Fact]
    public async Task A_sent_write_would_show_up_as_exactly_that()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        // The guard makes this impossible; the summary must still be able to say so if it ever happened.
        await Seed(factory,
            Line(1, "POST", RequestEndpoints.ScannerRoute, RequestOutcome.Sent, 202),
            Line(2, "POST", "v1.0/myorg/groups", RequestOutcome.Sent, 201),
            Line(3, "DELETE", RequestEndpoints.ScannerRoute, RequestOutcome.Sent, 200));

        var summary = (await client.GetFromJsonAsync<ReceiptResponse>("/api/requests", Json, Cancel))!.Summary;

        summary.SentNotGet.ShouldBe(3);
        summary.SentNotGetOtherThanScanner.ShouldBe(2);
    }

    [Fact]
    public async Task The_list_can_be_narrowed_to_one_outcome_and_limited()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Seed(factory, [.. Enumerable.Range(0, 30).Select(i => Line(i, "GET", "capacities", i % 3 == 0 ? RequestOutcome.Refused : RequestOutcome.Sent))]);

        var refused = await client.GetFromJsonAsync<ReceiptResponse>("/api/requests?outcome=Refused", Json, Cancel);
        var limited = await client.GetFromJsonAsync<ReceiptResponse>("/api/requests?limit=5", Json, Cancel);

        refused!.Items.Count.ShouldBe(10);
        refused.Items.ShouldAllBe(x => x.Outcome == RequestOutcome.Refused);
        refused.Summary.Sent.ShouldBe(20, "the summary always covers everything");
        limited!.Items.Count.ShouldBe(5);
        (await client.GetAsync("/api/requests?outcome=Nonsense", Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_import_history_lists_runs_newest_first_with_their_steps()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);

        for (var i = 0; i < 2; i++)
        {
            (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            for (var attempt = 0; attempt < 300; attempt++)
            {
                var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
                if (latest!.Run!.Status != Core.Estate.SyncStatus.Running) break;
                await Task.Delay(100, Cancel);
            }
        }

        var runs = await client.GetFromJsonAsync<List<SyncRunResponse>>("/api/sync/runs", Json, Cancel);

        runs!.Count.ShouldBe(2);
        runs[0].StartedAt.ShouldBeGreaterThan(runs[1].StartedAt);
        runs.ShouldAllBe(x => x.Status == Core.Estate.SyncStatus.Succeeded && x.Steps.Count == 7);

        // The demo fleet is simulated: importing it sends nothing to Microsoft.
        (await client.GetFromJsonAsync<ReceiptResponse>("/api/requests", Json, Cancel))!.Items.ShouldBeEmpty();
    }
}
