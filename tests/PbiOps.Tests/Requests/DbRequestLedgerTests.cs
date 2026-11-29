using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Requests;
using PbiOps.Data;

namespace PbiOps.Tests.Requests;

[Collection(PostgresCollection.Name)]
public sealed class DbRequestLedgerTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static MicrosoftRequest Line(DateTimeOffset at, string route, RequestOutcome outcome, int? status = 200, int? retryAfter = null) =>
        MicrosoftRequest.Create(at, "GET", "api.powerbi.com", route, outcome, status, 12, retryAfter, "id", null);

    [Fact]
    public async Task The_budget_counts_only_what_was_sent_on_that_route_in_the_window()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var ledger = factory.Services.GetRequiredService<IRequestLedger>();

        await ledger.RecordAsync(Line(Noon.AddMinutes(-70), "admin/groups", RequestOutcome.Sent), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-50), "admin/groups", RequestOutcome.Sent), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-10), "admin/groups", RequestOutcome.Sent), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-9), "admin/groups", RequestOutcome.Refused, null), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-8), "admin/groups", RequestOutcome.Replayed), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-7), "admin/groups", RequestOutcome.OverBudget, null), Cancel);
        await ledger.RecordAsync(Line(Noon.AddMinutes(-5), "capacities", RequestOutcome.Sent), Cancel);

        (await ledger.CountSentSinceAsync("admin/groups", Noon.AddHours(-1), Cancel)).ShouldBe(2);
        (await ledger.CountSentSinceAsync("capacities", Noon.AddHours(-1), Cancel)).ShouldBe(1);
        (await ledger.CountSentSinceAsync("fabric/gateways", Noon.AddHours(-1), Cancel)).ShouldBe(0);
    }

    [Fact]
    public async Task A_throttle_holds_until_its_time_and_is_lifted_by_a_later_success()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var ledger = factory.Services.GetRequiredService<IRequestLedger>();

        await ledger.RecordAsync(Line(Noon, "capacities", RequestOutcome.Sent, 429, retryAfter: 120), Cancel);

        (await ledger.GetThrottledUntilAsync("capacities", Noon.AddSeconds(60), Cancel)).ShouldBe(Noon.AddSeconds(120));
        (await ledger.GetThrottledUntilAsync("capacities", Noon.AddSeconds(121), Cancel)).ShouldBeNull();
        (await ledger.GetThrottledUntilAsync("admin/groups", Noon.AddSeconds(60), Cancel)).ShouldBeNull();

        await ledger.RecordAsync(Line(Noon.AddSeconds(30), "capacities", RequestOutcome.Sent, 200), Cancel);
        (await ledger.GetThrottledUntilAsync("capacities", Noon.AddSeconds(60), Cancel)).ShouldBeNull();
    }

    [Fact]
    public async Task The_receipt_survives_a_restart()
    {
        var database = await postgres.CreateDatabaseAsync();

        await using (var first = new FleetServerFactory(database))
        {
            await first.Services.GetRequiredService<IRequestLedger>()
                .RecordAsync(Line(Noon, "admin/groups", RequestOutcome.Sent), Cancel);
        }

        await using var second = new FleetServerFactory(database);
        (await second.Services.GetRequiredService<IRequestLedger>().CountSentSinceAsync("admin/groups", Noon.AddHours(-1), Cancel))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Long_values_are_cut_to_fit_and_stored()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var ledger = factory.Services.GetRequiredService<IRequestLedger>();
        var line = MicrosoftRequest.Create(
            Noon, "GET", "api.powerbi.com", "capacities", RequestOutcome.Failed, null, 5, null,
            new string('r', 400), new string('x', 2000));

        await ledger.RecordAsync(line, Cancel);

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.SingleAsync(Cancel);
        stored.Reason!.Length.ShouldBe(500);
        stored.RequestId!.Length.ShouldBe(100);
    }
}
