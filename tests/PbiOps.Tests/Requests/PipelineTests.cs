using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Requests;
using PbiOps.PowerBi.Http;

namespace PbiOps.Tests.Requests;

/// <summary>The handlers together: what reaches the network, and what the receipt says about it.</summary>
public sealed class PipelineTests : IDisposable
{
    private const string Pbi = "https://api.powerbi.com/v1.0/myorg";

    private readonly InMemoryLedger _ledger = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero));
    private readonly StubNetwork _network = new();
    private readonly string _snapshots = Directory.CreateTempSubdirectory("pbiops-snapshots-").FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_snapshots, recursive: true);

    private HttpClient Client(SnapshotMode mode = SnapshotMode.Off, StubNetwork? network = null) =>
        new(MicrosoftHttp.CreateHandler(
            RouteAllowlistTests.Scope, _ledger, _time,
            new MicrosoftHttpOptions { SnapshotMode = mode, SnapshotDirectory = _snapshots },
            network ?? _network));

    [Fact]
    public async Task An_allowed_read_reaches_the_network_and_is_on_the_receipt()
    {
        using var client = Client();

        var response = await client.GetAsync(Pbi + "/capacities", Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        _network.Requests.Count.ShouldBe(1);
        var line = _ledger.Lines.ShouldHaveSingleItem();
        line.Outcome.ShouldBe(RequestOutcome.Sent);
        line.Method.ShouldBe("GET");
        line.Host.ShouldBe("api.powerbi.com");
        line.Route.ShouldBe("capacities");
        line.Status.ShouldBe(200);
        line.RequestId.ShouldBe("stub-request-id");
    }

    [Theory]
    [MemberData(nameof(RouteAllowlistTests.KnownWrites), MemberType = typeof(RouteAllowlistTests))]
    public async Task A_write_never_reaches_the_network(string method, string url)
    {
        using var client = Client();
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT" or "PATCH") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        await Should.ThrowAsync<RequestRefusedException>(() => client.SendAsync(request, Cancel));

        _network.Requests.ShouldBeEmpty();
        _ledger.Lines.ShouldHaveSingleItem().Outcome.ShouldBe(RequestOutcome.Refused);
    }

    [Fact]
    public async Task A_refusal_is_recorded_without_ids_query_or_body()
    {
        using var client = Client();
        var workspace = Guid.NewGuid();

        await Should.ThrowAsync<RequestRefusedException>(() => client.PostAsync(
            $"{Pbi}/groups/{workspace}/users?token=super-secret",
            new StringContent("{\"emailAddress\":\"someone@example.com\"}", Encoding.UTF8, "application/json"), Cancel));

        var line = _ledger.Lines.ShouldHaveSingleItem();
        line.Route.ShouldBe("v1.0/myorg/groups/{id}/users");
        var stored = string.Join(' ', line.Route, line.Reason, line.Host, line.Method);
        stored.ShouldNotContain(workspace.ToString());
        stored.ShouldNotContain("super-secret");
        stored.ShouldNotContain("someone@example.com");
    }

    [Fact]
    public async Task An_out_of_scope_scan_never_reaches_the_network()
    {
        using var client = Client();
        var body = $$"""{"workspaces":["{{Guid.NewGuid()}}"]}""";

        await Should.ThrowAsync<RequestRefusedException>(() => client.PostAsync(
            Pbi + "/admin/workspaces/getInfo", new StringContent(body, Encoding.UTF8, "application/json"), Cancel));

        _network.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_in_scope_scan_is_sent_with_its_body_intact()
    {
        using var client = Client();
        var body = $$"""{"workspaces":["{{RouteAllowlistTests.WorkspaceA}}"]}""";

        await client.PostAsync(
            Pbi + "/admin/workspaces/getInfo?lineage=true&datasourceDetails=true",
            new StringContent(body, Encoding.UTF8, "application/json"), Cancel);

        _network.Bodies.ShouldHaveSingleItem().ShouldBe(body);
        _ledger.Lines.ShouldHaveSingleItem().Route.ShouldBe("admin/workspaces/getInfo");
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task A_redirect_is_not_followed(HttpStatusCode status)
    {
        var network = new StubNetwork { Respond = _ => new HttpResponseMessage(status) { Headers = { Location = new Uri("https://evil.test/") } } };
        using var client = Client(network: network);

        await Should.ThrowAsync<RequestRefusedException>(() => client.GetAsync(Pbi + "/capacities", Cancel));

        network.Requests.Count.ShouldBe(1, "the first request is sent, the redirect target is not");
        _ledger.Lines.ShouldHaveSingleItem().Outcome.ShouldBe(RequestOutcome.Refused);
    }

    [Fact]
    public async Task A_network_failure_is_on_the_receipt()
    {
        var network = new StubNetwork { Respond = _ => throw new HttpRequestException("connection reset") };
        using var client = Client(network: network);

        await Should.ThrowAsync<HttpRequestException>(() => client.GetAsync(Pbi + "/capacities", Cancel));

        var line = _ledger.Lines.ShouldHaveSingleItem();
        line.Outcome.ShouldBe(RequestOutcome.Failed);
        line.Route.ShouldBe("capacities");
    }

    /* ------------------------------- Rate budget ------------------------------- */

    [Fact]
    public async Task The_hourly_budget_stops_requests_before_the_network_and_refills_with_time()
    {
        using var client = Client();
        var url = $"{Pbi}/admin/groups?$top=10&$filter=capacityId eq '{RouteAllowlistTests.InScope}'";
        var budget = RateBudget.PerHour["admin/groups"];

        for (var i = 0; i < budget; i++) (await client.GetAsync(url, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var over = await Should.ThrowAsync<RateBudgetExceededException>(() => client.GetAsync(url, Cancel));

        over.Route.ShouldBe("admin/groups");
        _network.Requests.Count.ShouldBe(budget);
        _ledger.Lines[^1].Outcome.ShouldBe(RequestOutcome.OverBudget);

        // Another route has its own budget.
        (await client.GetAsync(Pbi + "/capacities", Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        _time.Advance(RateBudget.Window + TimeSpan.FromSeconds(1));
        (await client.GetAsync(url, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Every_route_has_a_budget_below_one_request_per_six_seconds()
    {
        foreach (var route in RouteAllowlist.RouteNames)
        {
            RateBudget.PerHour.GetValueOrDefault(route, RateBudget.DefaultPerHour).ShouldBeInRange(1, 600, route);
        }

        // The inventory route is the scarce one: Microsoft allows 50 an hour for the whole tenant.
        (RateBudget.PerHour["admin/groups"] + RateBudget.PerHour[RouteAllowlist.GroupsProbe]).ShouldBeLessThanOrEqualTo(30);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task When_Microsoft_says_wait_nothing_more_is_sent_until_the_time_has_passed()
    {
        var network = new StubNetwork
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(90)) } },
        };
        using var client = Client(network: network);

        (await client.GetAsync(Pbi + "/capacities", Cancel)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        _ledger.Lines[0].RetryAfterSeconds.ShouldBe(90);

        _time.Advance(TimeSpan.FromSeconds(60));
        var early = await Should.ThrowAsync<RateBudgetExceededException>(() => client.GetAsync(Pbi + "/capacities", Cancel));
        early.RetryAt.ShouldBe(_ledger.Lines[0].At.AddSeconds(90));
        network.Requests.Count.ShouldBe(1);

        _time.Advance(TimeSpan.FromSeconds(31));
        await client.GetAsync(Pbi + "/capacities", Cancel);
        network.Requests.Count.ShouldBe(2);
    }

    /* --------------------------------- Snapshots --------------------------------- */

    [Fact]
    public async Task A_recorded_answer_is_replayed_without_touching_the_network()
    {
        var live = new StubNetwork { Respond = _ => StubNetwork.Json("""{"value":[{"displayName":"recorded"}]}""") };
        using (var recorder = Client(SnapshotMode.Record, live))
        {
            await recorder.GetAsync(Pbi + "/capacities", Cancel);
        }

        var offline = new StubNetwork { Respond = _ => throw new InvalidOperationException("the network must not be used in replay") };
        using var player = Client(SnapshotMode.Replay, offline);

        var replayed = await player.GetAsync(Pbi + "/capacities", Cancel);

        (await replayed.Content.ReadAsStringAsync(Cancel)).ShouldContain("recorded");
        offline.Requests.ShouldBeEmpty();
        _ledger.Lines[^1].Outcome.ShouldBe(RequestOutcome.Replayed);
    }

    [Fact]
    public async Task Replay_fails_loudly_when_nothing_was_recorded_and_still_sends_nothing()
    {
        using var player = Client(SnapshotMode.Replay);

        await Should.ThrowAsync<SnapshotMissingException>(() => player.GetAsync(Pbi + "/capacities", Cancel));

        _network.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Replay_does_not_let_a_write_through_either()
    {
        using var player = Client(SnapshotMode.Replay);

        await Should.ThrowAsync<RequestRefusedException>(() => player.DeleteAsync($"{Pbi}/groups/{Guid.NewGuid()}", Cancel));
    }

    [Fact]
    public async Task Replayed_answers_do_not_use_up_the_budget()
    {
        var url = $"{Pbi}/admin/groups?$top=10&$filter=capacityId eq '{RouteAllowlistTests.InScope}'";
        using (var recorder = Client(SnapshotMode.Record))
        {
            await recorder.GetAsync(url, Cancel);
        }

        using var player = Client(SnapshotMode.Replay);
        for (var i = 0; i < RateBudget.PerHour["admin/groups"] + 5; i++)
        {
            (await player.GetAsync(url, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public void Recording_or_replaying_needs_a_directory() =>
        Should.Throw<ArgumentException>(() => MicrosoftHttp.CreateHandler(
            ReadScope.None, _ledger, _time, new MicrosoftHttpOptions { SnapshotMode = SnapshotMode.Replay }, _network));
}

internal sealed class InMemoryLedger : IRequestLedger
{
    public List<MicrosoftRequest> Lines { get; } = [];

    public Task RecordAsync(MicrosoftRequest request, CancellationToken cancellationToken)
    {
        Lines.Add(request);
        return Task.CompletedTask;
    }

    public Task<int> CountSentSinceAsync(string route, DateTimeOffset since, CancellationToken cancellationToken) =>
        Task.FromResult(Lines.Count(x => x.Route == route && x.Outcome == RequestOutcome.Sent && x.At >= since));

    public Task<DateTimeOffset?> GetThrottledUntilAsync(string route, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var last = Lines.LastOrDefault(x => x.Route == route && x.Outcome == RequestOutcome.Sent);
        DateTimeOffset? until = last is { Status: 429, RetryAfterSeconds: { } seconds } && last.At.AddSeconds(seconds) > now
            ? last.At.AddSeconds(seconds)
            : null;
        return Task.FromResult(until);
    }
}

/// <summary>Stands in for the network and counts what reached it.</summary>
internal sealed class StubNetwork : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; init; } = _ => Json("""{"value":[]}""");

    public static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
        Headers = { { "RequestId", "stub-request-id" } },
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
        return Respond(request);
    }
}
