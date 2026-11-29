using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Catalog;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Usage;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Usage;

public sealed class UsageRuleTests
{
    private static readonly Guid Alder = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Birch = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    private static readonly FleetFacts Fine = new(
        new Dictionary<Guid, string> { [Alder] = "Alder", [Birch] = "Birch" }, [], [], new Dictionary<Guid, List<CatalogKey>>(), [], [], [],
        new HashSet<Guid>(), RefreshWasRead: true, []);

    [Fact]
    public void A_customer_that_opened_nothing_and_a_standard_report_nobody_opens_are_worth_knowing_and_no_more()
    {
        var findings = FindingRules.Evaluate(Fine with
        {
            Inactive = [Birch, Guid.NewGuid()],
            Unopened = [(new CatalogKey("Assets-Analysis", CatalogKind.PowerBiReport), 40), (new CatalogKey("Budget-Listing", CatalogKind.PaginatedReport), 1)],
        });

        // A customer that is not known any more is left out.
        var quiet = findings.Where(x => x.Rule == FindingRules.NothingOpened).ShouldHaveSingleItem();
        (quiet.CustomerId, quiet.SubjectType, quiet.Severity).ShouldBe((Birch, "customer", FindingSeverity.Info));

        findings.Where(x => x.Rule == FindingRules.NeverOpened).Select(x => (x.SubjectType, x.SubjectId, x.Severity, x.Text)).ShouldBe([
            ("catalog-item", "PowerBiReport:Assets-Analysis", FindingSeverity.Info,
                "No customer opened this report in the last four weeks, though 40 customers have it. It may be one to retire rather than keep releasing."),
            ("catalog-item", "PaginatedReport:Budget-Listing", FindingSeverity.Info,
                "No customer opened this paginated report in the last four weeks, though 1 customer has it. It may be one to retire rather than keep releasing."),
        ]);
    }

    [Fact]
    public void Days_are_read_oldest_first_from_what_Microsoft_still_keeps_and_only_once_they_are_complete()
    {
        var now = new DateTimeOffset(2026, 11, 24, 1, 30, 0, TimeSpan.Zero);

        // Shortly after midnight yesterday may still be filling up, so it waits.
        var days = UsagePeriod.ToRead(now, new HashSet<DateOnly>());
        (days[0], days[^1], days.Count).ShouldBe((new DateOnly(2026, 10, 28), new DateOnly(2026, 11, 22), 26));

        var later = now.AddHours(1);
        UsagePeriod.ToRead(later, days.ToHashSet()).ShouldBe([new DateOnly(2026, 11, 23)]);
        UsagePeriod.Start(later).ShouldBe(new DateOnly(2026, 10, 28));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class UsageApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> ImportedClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        await Import(client);
        (await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel))
            .EnsureSuccessStatusCode();
        return client;
    }

    private static async Task Import(HttpClient client)
    {
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) return;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException();
    }

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    [Fact]
    public async Task Usage_needs_a_signed_in_operator()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync("/api/usage", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync($"/api/customers/{Guid.NewGuid()}/usage", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task After_an_import_the_fleet_shows_four_weeks_of_use_and_what_nobody_opens()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var usage = await Get<FleetUsage>(client, "/api/usage");

        usage.Reading.ShouldSatisfyAllConditions(
            x => x.On.ShouldBeTrue(),
            x => x.Complete.ShouldBeTrue(),
            x => x.DaysRead.ShouldBeInRange(UsagePeriod.DaysForFindings, UsagePeriod.ReadableDays),
            x => (x.To.DayNumber - x.From.DayNumber + 1).ShouldBe(UsagePeriod.Days));
        usage.Days.Count.ShouldBe(UsagePeriod.Days);
        usage.Totals.Views.ShouldBe(usage.Days.Sum(x => x.Counts.Views));
        usage.Totals.Views.ShouldBeGreaterThan(0);
        usage.Customers.Count.ShouldBe(DemoFleet.UatCustomerCount);
        usage.Customers.Sum(x => x.Counts.Views).ShouldBe(usage.Totals.Views);

        // The least used come first: what nobody opened, among them the two standard reports the demo never opens.
        var unopened = usage.Items.TakeWhile(x => x.OpenedBy == 0).ToList();
        unopened.Select(x => x.Name).ShouldBeSubsetOf(usage.Items.Where(x => x.Counts.Opened == 0).Select(x => x.Name));
        DemoFleet.NeverOpened.ShouldBeSubsetOf(unopened.Select(x => x.Name));
        usage.Items.Skip(unopened.Count).ShouldAllBe(x => x.OpenedBy > 0);

        var findings = await Get<FindingsResponse>(client, "/api/findings");
        findings.Findings.Where(x => x.Rule == FindingRules.NeverOpened).Select(x => x.SubjectName)
            .ShouldBe(unopened.Where(x => x.Customers > 0).Select(x => x.Name), ignoreOrder: true);
        findings.Findings.Where(x => x.Rule == FindingRules.NothingOpened).Select(x => x.Customer!.Id)
            .ShouldBe(usage.Customers.Where(x => x.Reports > 0 && x.Counts.Opened == 0).Select(x => x.CustomerId), ignoreOrder: true);
    }

    [Fact]
    public async Task A_customer_shows_how_often_each_of_its_reports_was_opened()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        var busiest = (await Get<FleetUsage>(client, "/api/usage")).Customers.MaxBy(x => x.Counts.Views)!;

        var usage = await Get<OneCustomerUsage>(client, $"/api/customers/{busiest.CustomerId}/usage");

        usage.Totals.ShouldBe(busiest.Counts);
        usage.Reports.Count.ShouldBe(busiest.Reports);
        usage.Reports.Count(x => x.Counts.Opened > 0).ShouldBe(busiest.ReportsOpened);
        usage.Reports.ShouldBe(usage.Reports.OrderByDescending(x => x.Counts.Opened).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
        usage.Reports.Where(x => x.Counts.Views > 0).ShouldAllBe(x => x.LastOpened != null && x.MostViewers >= 1 && x.MostViewers <= x.Counts.Views);
        usage.Reports.Where(x => DemoFleet.NeverOpened.Contains(x.Name)).ShouldAllBe(x => x.Counts.Opened == 0 && x.LastOpened == null);

        (await client.GetAsync($"/api/customers/{Guid.NewGuid()}/usage", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_owner_switches_the_activity_log_off_and_nothing_is_then_said_about_what_nobody_opens()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var off = await client.PutAsJsonAsync("/api/connection/usage", new { read = false }, Cancel);
        off.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await off.Content.ReadFromJsonAsync<ConnectionResponse>(Json, Cancel))!.ReadsUsage.ShouldBeFalse();
        (await client.PutAsJsonAsync("/api/connection/usage", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var usage = await Get<FleetUsage>(client, "/api/usage");
        (usage.Reading.On, usage.Reading.Complete).ShouldBe((false, false));
        // What was read stays to look at; it is only no longer added to, or judged.
        usage.Totals.Views.ShouldBeGreaterThan(0);
        (await Get<FindingsResponse>(client, "/api/findings")).Findings
            .ShouldNotContain(x => x.Rule == FindingRules.NeverOpened || x.Rule == FindingRules.NothingOpened);
    }
}
