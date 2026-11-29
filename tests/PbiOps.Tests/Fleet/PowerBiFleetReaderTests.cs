using System.Net;
using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.PowerBi;
using PbiOps.PowerBi.Http;
using PbiOps.Simulator;
using PbiOps.Tests.Requests;

namespace PbiOps.Tests.Fleet;

internal static class PowerBiReaderHarness
{
    /// <summary>Both capacities and every workspace in the fake estate, as after a first import.</summary>
    public static readonly ReadScope BothCapacities = new(
        [DemoFleet.Production.Id, DemoFleet.Uat.Id], FakePowerBi.Estate.Values.SelectMany(x => x).Select(x => x.Id));

    /// <summary>The real reader, the real guard, receipt and budget, over a fake network.</summary>
    public static PowerBiFleetReader Create(
        FakePowerBi network, IRequestLedger ledger, IReadScope? scope = null, FakeCredential? credential = null) =>
        new(
            credential ?? new FakeCredential(),
            scope ?? BothCapacities,
            MicrosoftHttp.CreateHandler(scope ?? BothCapacities, ledger, new FakeTimeProvider(), new MicrosoftHttpOptions(), network));
}

/// <summary>A ledger whose budget never runs out, for tests that read the estate many times.</summary>
internal sealed class UnlimitedLedger : IRequestLedger
{
    public List<MicrosoftRequest> Lines { get; } = [];

    public Task RecordAsync(MicrosoftRequest request, CancellationToken cancellationToken)
    {
        Lines.Add(request);
        return Task.CompletedTask;
    }

    public Task<int> CountSentSinceAsync(string route, DateTimeOffset since, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<DateTimeOffset?> GetThrottledUntilAsync(string route, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult<DateTimeOffset?>(null);
}

/// <summary>The Power BI reader is held to the same contract as the simulator.</summary>
public sealed class PowerBiFleetReaderContractTests : FleetReaderContract
{
    static PowerBiFleetReaderContractTests() => PowerBiFleetReader.ScanPollInterval = TimeSpan.Zero;

    protected override IFleetReader CreateReader() => PowerBiReaderHarness.Create(new FakePowerBi(), new UnlimitedLedger());
}

public sealed class PowerBiFleetReaderTests
{
    private readonly FakePowerBi _network = new();
    private readonly InMemoryLedger _ledger = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<List<WorkspaceInfo>> Read(IFleetReader reader, params Guid[] capacityIds)
    {
        var workspaces = new List<WorkspaceInfo>();
        await foreach (var workspace in reader.GetWorkspacesAsync(capacityIds, Cancel)) workspaces.Add(workspace);
        return workspaces;
    }

    [Fact]
    public async Task It_reads_exactly_what_Microsoft_holds()
    {
        using var reader = PowerBiReaderHarness.Create(_network, new UnlimitedLedger());

        var read = await Read(reader, DemoFleet.Uat.Id);

        var expected = FakePowerBi.Estate[DemoFleet.Uat.Id];
        read.Count.ShouldBe(expected.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            read[i].Id.ShouldBe(expected[i].Id);
            read[i].Name.ShouldBe(expected[i].Name);
            read[i].CapacityId.ShouldBe(expected[i].CapacityId);
            read[i].Reports.ShouldBe(expected[i].Reports);
            read[i].SemanticModels.ShouldBe(expected[i].SemanticModels);
            read[i].Access.ShouldBe(expected[i].Access);
            read[i].AccessKnown.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task The_scan_is_asked_who_has_access_and_says_it_for_each_workspace_and_for_nothing_else()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);
        var expected = FakePowerBi.Estate[DemoFleet.Uat.Id].Take(3).ToList();

        var scan = await reader.ScanAsync([.. expected.Select(x => x.Id)], Cancel);

        // Microsoft's replacement for the users it will stop listing with workspaces: the same scan, asked for users too.
        _network.Calls.First(x => x.Method == "POST").PathAndQuery
            .ShouldBe("/v1.0/myorg/admin/workspaces/getInfo?lineage=true&datasourceDetails=true&getArtifactUsers=true");
        _network.Calls.Count(x => x.Method != "GET").ShouldBe(1);

        scan.Access.Keys.Order().ShouldBe(expected.Select(x => x.Id).Order());
        foreach (var workspace in expected) scan.Access[workspace.Id].ShouldBe(workspace.Access);
        // Who may open a single model comes back with the same question and is not read into anything.
        scan.Access.Values.SelectMany(x => x).ShouldNotContain(x => x.PrincipalId == "someone@example.test");
        scan.Datasources.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_scan_that_names_nobody_anywhere_has_not_spoken_of_access()
    {
        _network.UsersInScan = false;
        using var reader = PowerBiReaderHarness.Create(_network, new UnlimitedLedger());

        var scan = await reader.ScanAsync([.. FakePowerBi.Estate[DemoFleet.Uat.Id].Take(3).Select(x => x.Id)], Cancel);

        scan.Access.ShouldBeEmpty();
        scan.Datasources.ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("Empty")]
    [InlineData("Refused")]
    public async Task When_Microsoft_stops_listing_users_with_workspaces_the_list_still_reads_and_says_it_does_not_know(string how)
    {
        _network.UsersWithWorkspaces = how;
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);

        var read = await Read(reader, DemoFleet.Production.Id);

        // Everything else is read as before, and no workspace is taken for one that everybody has left.
        read.Count.ShouldBe(150);
        read.Count(x => x.AccessKnown || x.Access.Count > 0).ShouldBe(0);
        read.Sum(x => x.Reports.Count).ShouldBe(FakePowerBi.Estate[DemoFleet.Production.Id].Sum(x => x.Reports.Count));

        var asked = _network.Calls.Select(x => x.PathAndQuery.Contains("users")).ToList();
        if (how == "Refused")
        {
            // Asked with users once, refused, asked again without, and not asked with users again for the next page.
            asked.ShouldBe([true, false, false]);
            _ledger.Lines.Select(x => x.Status).ShouldBe([400, 200, 200]);
        }
        else
        {
            asked.ShouldBe([true, true]);
        }
    }

    [Fact]
    public async Task It_pages_through_a_capacity_with_one_request_per_hundred_workspaces()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);

        (await Read(reader, DemoFleet.Production.Id)).Count.ShouldBe(150);

        _ledger.Lines.Select(x => x.Route).ShouldBe(["admin/groups", "admin/groups"]);
        _network.Calls.ShouldAllBe(x => x.Method == "GET");
    }

    [Fact]
    public async Task A_capacity_outside_the_scope_is_skipped_without_a_request()
    {
        var scope = new ReadScope([DemoFleet.Uat.Id], []);
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, scope);

        var read = await Read(reader, DemoFleet.Production.Id, DemoFleet.Uat.Id);

        read.ShouldAllBe(x => x.CapacityId == DemoFleet.Uat.Id);
        _network.Calls.ShouldAllBe(x => x.PathAndQuery.Contains(DemoFleet.Uat.Id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Capacities_are_listed_without_a_workspace_count()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);

        var capacities = await reader.GetCapacitiesAsync(Cancel);

        capacities.Select(x => (x.Id, x.Name, x.Sku)).ShouldBe([
            (DemoFleet.Production.Id, "demo-production", "A2"), (DemoFleet.Uat.Id, "demo-uat", "A1")]);
        capacities.ShouldAllBe(x => x.WorkspaceCount == null && x.State == "Active");
    }

    [Theory]
    [InlineData("Admin", CapacityRight.Admin)]
    [InlineData("Assign", CapacityRight.Assign)]
    [InlineData("None", CapacityRight.None)]
    public async Task Each_capacity_carries_what_the_identity_may_do_with_it(string said, CapacityRight read)
    {
        _network.CapacityRight = said;
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);

        (await reader.GetCapacitiesAsync(Cancel)).ShouldAllBe(x => x.Right == read);
    }

    /* ------------------------------ Connection check ------------------------------ */

    [Fact]
    public async Task A_working_connection_passes_every_check_with_five_reads_and_no_scope()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None);

        var results = await reader.CheckAsync(Cancel);

        results.Select(x => x.Key).ShouldBe(Capability.All);
        results.ShouldAllBe(x => x.Status == CapabilityStatus.Ok);
        results.Single(x => x.Key == Capability.Capacities).Detail.ShouldBe("2 capacities are visible.");
        results.Single(x => x.Key == Capability.Connections).Detail.ShouldBe($"{FakePowerBi.AllConnections.Count} connections are visible.");

        // This is the whole footprint of a connection check on a tenant.
        _ledger.Lines.Select(x => $"{x.Method} {x.Route}").ShouldBe([
            "GET capacities",
            "GET admin/groups (probe)",
            "GET fabric/gateways",
            "GET fabric/connections",
            "GET fabric/connections",
        ]);
        _ledger.Lines.ShouldAllBe(x => x.Outcome == RequestOutcome.Sent && x.Status == 200);
        var probe = _network.Calls.Single(x => x.PathAndQuery.Contains("admin/groups")).PathAndQuery;
        probe.ShouldContain("$top=1");
        probe.ShouldContain(Guid.Empty.ToString(), Case.Insensitive, "the probe names a capacity that does not exist, so it reads nothing");
        probe.ShouldNotContain(DemoFleet.Production.Id.ToString(), Case.Insensitive);
    }

    [Fact]
    public async Task A_day_of_the_activity_log_becomes_counts_per_report_in_scope_and_nothing_else()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);
        var day = new DateOnly(2026, 11, 18);
        var uat = FakePowerBi.Estate[DemoFleet.Uat.Id];
        var asked = uat.Select(x => x.Id).Append(FakePowerBi.ElsewhereWorkspace).ToList();

        var views = await reader.GetReportViewsAsync(day, asked, Cancel);

        // Exactly what was opened in the workspaces in scope, with people counted, not named. The other workspace,
        // the export and the dashboard are dropped, even though the reader was asked about the other workspace.
        var expected = uat.SelectMany(x => DemoFleet.Views(x, day)).ToList();
        expected.ShouldNotBeEmpty();
        views.OrderBy(x => x.ReportId).ShouldBe(expected.OrderBy(x => x.ReportId));

        // One day, one filter, and the second page asked of the one host on the list, not the regional one Microsoft named.
        // The page that says it is the last is not followed, though it carries a token.
        _network.Calls.Count.ShouldBe(2);
        _network.Calls[0].PathAndQuery.ShouldBe(
            "/v1.0/myorg/admin/activityevents?startDateTime='2026-11-18T00:00:00.000Z'&endDateTime='2026-11-18T23:59:59.999Z'&$filter=Activity eq 'viewreport'");
        _network.Calls[1].PathAndQuery.ShouldBe("/v1.0/myorg/admin/activityevents?continuationToken='page-2|2026-11-18'");
        _ledger.Lines.ShouldAllBe(x => x.Route == RouteAllowlist.ActivityEvents && x.Host == RouteAllowlist.PowerBiHost && x.Outcome == RequestOutcome.Sent);
    }

    [Fact]
    public async Task A_persons_subscriptions_are_read_page_by_page_by_their_id()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);
        var expected = DemoFleet.Subscriptions([.. FakePowerBi.Estate.Values.SelectMany(x => x)], DemoFleet.OperatorId).ToList();
        expected.Count.ShouldBeGreaterThan(2);

        var read = await reader.GetSubscriptionsAsync(DemoFleet.OperatorId, Cancel);

        // Everything the person owns comes back, the dashboard too: which are kept is the importer's business. Who receives
        // a subscription is not part of what is read.
        read.Where(x => x.Id != FakePowerBi.DashboardSubscription).OrderBy(x => x.Id).ShouldBe(expected.OrderBy(x => x.Id));
        read.ShouldContain(x => x.Id == FakePowerBi.DashboardSubscription && x.OwnerId == DemoFleet.OperatorId);

        // The person is named by ID, never by address, and the second page is asked of the one host on the list.
        _network.Calls.Select(x => x.PathAndQuery).ShouldBe(
        [
            $"/v1.0/myorg/admin/users/{DemoFleet.OperatorId}/subscriptions",
            $"/v1.0/myorg/admin/users/{DemoFleet.OperatorId}/subscriptions?continuationToken=page-2",
        ]);
        _ledger.Lines.ShouldAllBe(x => x.Route == RouteAllowlist.UserSubscriptions && x.Method == "GET" && x.Outcome == RequestOutcome.Sent);
    }

    [Fact]
    public async Task A_paginated_reports_definition_is_fetched_and_a_power_bi_file_is_never_handed_back()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);
        var workspace = FakePowerBi.Estate[DemoFleet.Uat.Id].First(x => x.Reports.Any(r => r.Kind == ReportKind.Paginated) && x.Reports.Any(r => r.Kind == ReportKind.PowerBi));
        var paginated = workspace.Reports.First(x => x.Kind == ReportKind.Paginated);
        var interactive = workspace.Reports.First(x => x.Kind == ReportKind.PowerBi);

        (await reader.GetReportDefinitionAsync(workspace.Id, paginated.Id, Cancel)).ShouldBe(DemoFleet.Definition(paginated.Name));
        _ledger.Lines.Last().Route.ShouldBe(RouteAllowlist.ReportDefinition);

        // Power BI hands back a .pbix for an interactive report. It can hold the customer's data, so it is dropped.
        (await Should.ThrowAsync<ReportFileUnavailableException>(() => reader.GetReportDefinitionAsync(workspace.Id, interactive.Id, Cancel)))
            .Message.ShouldBe("Power BI did not hand back a paginated report definition, so nothing was kept.");

        _network.Failures["/export"] = HttpStatusCode.Forbidden;
        (await Should.ThrowAsync<ReportFileUnavailableException>(() => reader.GetReportDefinitionAsync(workspace.Id, paginated.Id, Cancel)))
            .Message.ShouldStartWith("Power BI refused to hand out the file (403).");

        // A workspace out of scope is not asked about at all.
        var calls = _network.Calls.Count;
        await Should.ThrowAsync<ReportFileUnavailableException>(() => reader.GetReportDefinitionAsync(FakePowerBi.ElsewhereWorkspace, paginated.Id, Cancel));
        _network.Calls.Count.ShouldBe(calls);
    }

    [Fact]
    public async Task Without_a_workspace_in_scope_the_activity_log_is_not_asked()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger);

        (await reader.GetReportViewsAsync(new DateOnly(2026, 11, 18), [FakePowerBi.ElsewhereWorkspace], Cancel)).ShouldBeEmpty();
        _network.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_token_is_never_written_to_the_receipt()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None);

        await reader.CheckAsync(Cancel);

        foreach (var line in _ledger.Lines)
        {
            string.Join('|', line.Method, line.Host, line.Route, line.Reason, line.RequestId).ShouldNotContain(FakePowerBi.Token);
        }
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_sent_and_the_other_checks_say_why()
    {
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None, new FakeCredential(works: false));

        var results = await reader.CheckAsync(Cancel);

        results[0].Key.ShouldBe(Capability.SignIn);
        results[0].Status.ShouldBe(CapabilityStatus.Failed);
        results[0].Detail!.ShouldContain("az login");
        results.Skip(1).ShouldAllBe(x => x.Status == CapabilityStatus.Unknown);
        _network.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_admin_api_is_explained_and_the_other_checks_still_run()
    {
        _network.Failures["/admin/groups"] = HttpStatusCode.Forbidden;
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None);

        var results = await reader.CheckAsync(Cancel);

        var inventory = results.Single(x => x.Key == Capability.Inventory);
        inventory.Status.ShouldBe(CapabilityStatus.Failed);
        inventory.Detail!.ShouldContain("Fabric administrator");
        results.Where(x => x.Key != Capability.Inventory).ShouldAllBe(x => x.Status == CapabilityStatus.Ok);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "401")]
    [InlineData(HttpStatusCode.TooManyRequests, "429")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task A_failure_names_the_status_and_never_throws(HttpStatusCode status, string expected)
    {
        _network.Failures["/v1/gateways"] = status;
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None);

        var results = await reader.CheckAsync(Cancel);

        var gateways = results.Single(x => x.Key == Capability.Gateways);
        gateways.Status.ShouldBe(CapabilityStatus.Failed);
        gateways.Detail!.ShouldContain(expected);
    }

    [Fact]
    public async Task The_SDK_does_not_retry_on_its_own()
    {
        _network.Failures["/capacities"] = HttpStatusCode.ServiceUnavailable;
        using var reader = PowerBiReaderHarness.Create(_network, _ledger, ReadScope.None);

        await reader.CheckAsync(Cancel);

        _network.Calls.Count(x => x.PathAndQuery.EndsWith("/capacities")).ShouldBe(1);
    }
}
