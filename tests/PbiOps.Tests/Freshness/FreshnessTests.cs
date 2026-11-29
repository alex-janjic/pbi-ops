using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Fleet;
using PbiOps.Core.Freshness;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Freshness;

public sealed class FreshnessRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static ModelRefresh Model(string name, double? hoursAgo, bool hasRecord = true, int? promise = 24) =>
        new(Guid.NewGuid(), name, hasRecord, hoursAgo is { } h ? Now.AddHours(-h) : null, promise);

    [Fact]
    public void A_customers_data_is_as_old_as_its_stalest_model_and_models_that_read_live_do_not_count()
    {
        var fresh = FreshnessRules.Of(Customer, [Model("Sales", 3), Model("Orders", 10), Model("Live", 500, hasRecord: false)], Now);
        (fresh.Status, fresh.AgeHours, fresh.Oldest, fresh.Models, fresh.DataAsOf).ShouldBe((FreshnessStatus.Fresh, 10, "Orders", 2, Now.AddHours(-10)));

        var stale = FreshnessRules.Of(Customer, [Model("Sales", 3), Model("Budget", 30)], Now);
        (stale.Status, stale.Oldest).ShouldBe((FreshnessStatus.Stale, "Budget"));

        FreshnessRules.Of(Customer, [Model("Live", null, hasRecord: false)], Now).Status.ShouldBe(FreshnessStatus.NotApplicable);
    }

    [Fact]
    public void A_model_never_seen_to_succeed_makes_the_age_unknown_unless_the_promise_is_already_broken()
    {
        var unknown = FreshnessRules.Of(Customer, [Model("Sales", 3), Model("Budget", null)], Now);
        (unknown.Status, unknown.Oldest, unknown.AgeHours, unknown.DataAsOf).ShouldBe((FreshnessStatus.Unknown, "Budget", null, Now.AddHours(-3)));

        FreshnessRules.Of(Customer, [Model("Sales", 50), Model("Budget", null)], Now).Status.ShouldBe(FreshnessStatus.Stale);
    }

    [Fact]
    public void Each_model_is_held_to_its_own_promise_and_one_that_is_not_counted_says_nothing()
    {
        // A monthly model twenty days old is on time, and does not hide the daily one.
        var onTime = FreshnessRules.Of(Customer, [Model("Sales", 5), Model("Monthly", 480, promise: 840), Model("Static", 7000, promise: null)], Now);
        (onTime.Status, onTime.Oldest, onTime.PromiseHours, onTime.Models).ShouldBe((FreshnessStatus.Fresh, "Monthly", 840, 2));

        var daily = FreshnessRules.Of(Customer, [Model("Sales", 30), Model("Monthly", 480, promise: 840)], Now);
        (daily.Status, daily.Oldest, daily.AgeHours, daily.PromiseHours).ShouldBe((FreshnessStatus.Stale, "Sales", 30, 24));

        var monthly = FreshnessRules.Of(Customer, [Model("Sales", 5), Model("Monthly", 1032, promise: 840)], Now);
        (monthly.Status, monthly.Oldest).ShouldBe((FreshnessStatus.Stale, "Monthly"));

        FreshnessRules.Of(Customer, [Model("Static", 7000, promise: null)], Now).Status.ShouldBe(FreshnessStatus.NotApplicable);
    }

    [Fact]
    public void A_failed_refresh_keeps_the_last_success_that_was_seen_and_a_model_that_stops_refreshing_forgets_it()
    {
        var model = SemanticModel.Create(Guid.NewGuid(), new SemanticModelInfo(Guid.NewGuid(), "Sales", true, null), Guid.NewGuid());
        var id = model.Id;

        model.RecordRefresh(new RefreshInfo(id, "Completed", Now.AddHours(-5), Now.AddHours(-4), true));
        model.LastSucceededAt.ShouldBe(Now.AddHours(-4));

        model.RecordRefresh(new RefreshInfo(id, "Failed", Now.AddHours(-1), Now, true));
        model.LastSucceededAt.ShouldBe(Now.AddHours(-4));

        model.RecordRefresh(null);
        model.LastSucceededAt.ShouldBeNull();
    }

    [Fact]
    public void Ages_are_said_as_a_person_says_them() =>
        new[] { 0.5, 1, 5.4, 47, 72 }.Select(FreshnessRules.Age).ShouldBe(["less than an hour", "1 hour", "5 hours", "47 hours", "3 days"]);
}

[Collection(PostgresCollection.Name)]
public sealed class FreshnessApiTests(PostgresFixture postgres)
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

    private static async Task<FleetFreshnessResponse> Freshness(HttpClient client) =>
        (await client.GetFromJsonAsync<FleetRefreshResponse>("/api/fleet/refresh", Json, Cancel))!.Freshness!;

    [Fact]
    public async Task Each_customer_has_a_data_age_and_the_ones_older_than_promised_are_findings()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);

        var freshness = await Freshness(client);

        freshness.PromiseHours.ShouldBe(24);
        (freshness.Fresh + freshness.Stale + freshness.Unknown).ShouldBe(freshness.Customers.Count);
        freshness.Fresh.ShouldBeGreaterThan(freshness.Stale);
        freshness.Stale.ShouldBeGreaterThan(0);
        freshness.Customers.Where(x => x.Freshness.Status == FreshnessStatus.Stale).ShouldAllBe(x => x.Freshness.AgeHours >= 24 && x.Freshness.Oldest != null);
        freshness.Customers.Where(x => x.Freshness.Status == FreshnessStatus.Fresh).ShouldAllBe(x => x.Freshness.AgeHours <= 24.1);
        // Ages are shown to a tenth of an hour, so one just past the promise reads as the promise itself.
        // Older than promised comes first, the oldest of those first.
        freshness.Customers.Take(freshness.Stale).ShouldAllBe(x => x.Freshness.Status == FreshnessStatus.Stale);
        freshness.Customers.Take(freshness.Stale).Select(x => x.Freshness.AgeHours).ShouldBeInOrder(SortDirection.Descending);

        // Customers were confirmed after the import, so nothing was noted yet: the record starts with the next import.
        (freshness.Kept, freshness.Looks).ShouldBe((null, 0));

        var findings = (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!.Findings
            .Where(x => x.Rule == FindingRules.DataStale).ToList();
        findings.Select(x => x.Customer!.Id).ShouldBe(freshness.Customers.Where(x => x.Freshness.Status == FreshnessStatus.Stale).Select(x => x.Customer.Id), ignoreOrder: true);
        findings.ShouldAllBe(x => x.Severity == FindingSeverity.Warning && x.Text.Contains("older than the 24 hours promised. Held back by "));

        // The fleet and the customer's own page say the same.
        var customers = (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;
        var stalest = freshness.Customers[0];
        customers.Single(x => x.Id == stalest.Customer.Id).Freshness!.Status.ShouldBe(FreshnessStatus.Stale);
        (await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{stalest.Customer.Id}", Json, Cancel))!.Customer.Freshness!.Oldest
            .ShouldBe(stalest.Freshness.Oldest);
    }

    [Fact]
    public async Task Each_import_notes_the_ages_and_the_record_is_read_against_the_promise_an_owner_sets()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        await Import(client);

        var day = await Freshness(client);
        day.Looks.ShouldBe(day.Fresh + day.Stale);
        day.Kept.ShouldBe(Math.Round((double)day.Fresh / day.Looks, 4));

        // A looser promise turns the record over at once, because ages are noted, not verdicts.
        var month = (await (await client.PutAsJsonAsync("/api/fleet/freshness", new { hours = 720 }, Cancel)).Content.ReadFromJsonAsync<FleetFreshnessResponse>(Json, Cancel))!;
        month.PromiseHours.ShouldBe(720);
        month.Stale.ShouldBeLessThan(day.Stale);
        month.Kept!.Value.ShouldBeGreaterThan(day.Kept!.Value);
        month.Customers.Where(x => x.Freshness.Status == FreshnessStatus.Stale).ShouldAllBe(x => x.Freshness.AgeHours >= 720);

        // A model can be held to its own promise, or left out, by its name, for every customer that has it.
        var stalest = month.Customers.FirstOrDefault(x => x.Freshness.Status == FreshnessStatus.Stale) ?? day.Customers[0];
        var model = stalest.Freshness.Oldest!;
        month.Models!.Single(x => x.Name == model).ShouldSatisfyAllConditions(x => x.Hours.ShouldBeNull(), x => x.Counted.ShouldBeTrue());

        var own = (await (await client.PutAsJsonAsync("/api/fleet/freshness/models", new { name = model, hours = 2 }, Cancel)).Content.ReadFromJsonAsync<FleetFreshnessResponse>(Json, Cancel))!;
        own.Models!.Single(x => x.Name == model).Hours.ShouldBe(2);
        own.Stale.ShouldBeGreaterThanOrEqualTo(month.Stale);

        var left = (await (await client.PutAsJsonAsync("/api/fleet/freshness/models", new { name = model, counted = false }, Cancel)).Content.ReadFromJsonAsync<FleetFreshnessResponse>(Json, Cancel))!;
        left.Models!.Single(x => x.Name == model).Counted.ShouldBeFalse();
        left.Customers.ShouldNotContain(x => x.Freshness.Oldest == model);

        var back = (await (await client.PutAsJsonAsync("/api/fleet/freshness/models", new { name = model }, Cancel)).Content.ReadFromJsonAsync<FleetFreshnessResponse>(Json, Cancel))!;
        back.Models!.Single(x => x.Name == model).ShouldSatisfyAllConditions(x => x.Hours.ShouldBeNull(), x => x.Counted.ShouldBeTrue());
        back.Stale.ShouldBe(month.Stale);

        (await client.PutAsJsonAsync("/api/fleet/freshness/models", new { name = model, hours = 0 }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PutAsJsonAsync("/api/fleet/freshness/models", new { name = "" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        foreach (var hours in new int?[] { 0, 721, null })
        {
            (await client.PutAsJsonAsync("/api/fleet/freshness", new { hours }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await Freshness(client)).PromiseHours.ShouldBe(720);
    }
}
