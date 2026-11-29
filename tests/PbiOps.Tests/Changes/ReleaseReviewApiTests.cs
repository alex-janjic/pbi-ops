using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using static PbiOps.Tests.Changes.ReleaseReviewTests;

namespace PbiOps.Tests.Changes;

/// <summary>
/// A release reviewed and a rollout taken back, through the API, in the demo fleet: what the files declare is
/// compared, the checks are read before the rollout, and the rollback puts back what plans had published.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ReleaseReviewApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> DemoFleetClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(client);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task WaitForImport(HttpClient client)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) return;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The import did not finish.");
    }

    private static async Task<ReleaseResponse> Uploaded(HttpClient client, string name, byte[] content, string version)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await client.PostAsync(
            $"/api/releases?fileName={Uri.EscapeDataString(name + ".rdl")}&name={Uri.EscapeDataString(name)}&version={version}", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
    }

    private static async Task<ReleaseDetailResponse> Review(HttpClient client, Guid id, Guid? since = null) =>
        (await client.GetFromJsonAsync<ReleaseDetailResponse>($"/api/releases/{id}{(since is null ? "" : $"?since={since}")}", Json, Cancel))!;

    private static async Task<PlanResponse> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

    /// <summary>Applies the plan, waits for it to stop and for the import that follows it.</summary>
    private static async Task<PlanResponse> Applied(HttpClient client, PlanResponse plan)
    {
        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 900; attempt++)
        {
            plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{plan.Plan.Id}", Json, Cancel))!;
            if (plan.Plan.Status != PlanStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        plan.Plan.Status.ShouldBe(PlanStatus.Succeeded, plan.Plan.Detail);
        await Task.Delay(300, Cancel);
        await WaitForImport(client);
        return plan;
    }

    /// <summary>A standard paginated report that some customers lack, so a rollout to everyone both updates and adds.</summary>
    private static async Task<CatalogItemResponse> ReportSomeLack(HttpClient client) =>
        (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!.Items
            .First(x => x is { IsStandard: true, Kind: CatalogKind.PaginatedReport, Missing: > 1 });

    [Theory]
    [InlineData("/api/releases/0198a000-0000-7000-8000-000000000000")]
    public async Task A_release_is_reviewed_only_by_a_signed_in_operator(string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync(path, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_release_says_what_is_in_it_what_changed_since_the_one_before_and_what_was_checked()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var report = await ReportSomeLack(client);
        var one = await Uploaded(client, report.Name, Rdl(Parameter("Year", "Integer", "2026"), Source("Main"), Dataset("Lines", fields: ["Id"])), "1");
        var two = await Uploaded(client, report.Name, Rdl(Parameter("Year", "Integer", "2026") + Parameter("Region"), Source("Main"), Dataset("Lines", fields: ["Id", "Total"])), "2");
        var three = await Uploaded(client, report.Name, Rdl(Parameter("Year", "Integer", "2026"), Source("Main"), Dataset("Lines", fields: ["Id"])), "3");

        // The first release has nothing before it.
        var first = await Review(client, one.Id);
        first.Since.ShouldBeNull();
        first.Changes.ShouldBeEmpty();
        first.Others.Select(x => x.Version).ShouldBe(["3", "2"]);
        first.Contents.ShouldSatisfyAllConditions(
            x => x.Readable.ShouldBeTrue(),
            x => x.Parameters.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                p => (p.Name, p.DataType, p.MultiValue, p.Hidden, p.NeedsValue, p.Choices).ShouldBe(("Year", "Integer", false, false, false, 0)),
                p => p.DefaultValues.ShouldBe(["2026"])),
            x => x.DataSources.ShouldHaveSingleItem().ShouldBe(new ReleaseDataSourceResponse("Main", "ODBC")),
            x => x.Datasets.ShouldHaveSingleItem().ShouldBe(new ReleaseDatasetResponse("Lines", "Main", 1)));
        first.CustomersOnIt.ShouldBe(0);

        // The second is compared with the one uploaded just before it.
        var second = await Review(client, two.Id);
        second.Since!.Version.ShouldBe("1");
        second.SameFile.ShouldBeFalse();
        second.Changes.Select(x => (x.Area, x.Kind, x.Name, x.NeedsFollowing)).ShouldBe(
        [
            ("parameter", ReleaseChangeKind.Added, "Region", true),
            ("dataset", ReleaseChangeKind.Changed, "Lines", false),
        ]);
        second.Checks.Select(x => x.Code).ShouldBe([ReleaseChecks.Callers, ReleaseChecks.Connection]);
        second.Checks[0].Status.ShouldBe(CheckStatus.Warning);
        // A few demo customers have no connection, and the check names them instead of passing.
        second.Checks[1].ShouldSatisfyAllConditions(x => x.Status.ShouldBe(CheckStatus.Warning), x => x.Text.ShouldContain("it cannot be told which connection it reads through"));

        // The third is the first file again: compared with the second it differs, with the first it is the same file.
        var third = await Review(client, three.Id);
        (third.Release.Latest, third.Since!.Version).ShouldBe((true, "2"));
        third.Changes.Select(x => x.Kind).ShouldBe([ReleaseChangeKind.Removed, ReleaseChangeKind.Changed]);
        third.Checks.ShouldContain(x => x.Code == ReleaseChecks.SameFile && x.Text.StartsWith("This is the same file as release 1."));
        var same = await Review(client, three.Id, one.Id);
        (same.Since!.Version, same.SameFile, same.Changes.Count).ShouldBe(("1", true, 0));

        (await client.GetAsync($"/api/releases/{Guid.NewGuid()}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // What the checks found is in the rollout's plan, where whoever applies it reads it.
        var rollout = await Create(client, new { kind = "Rollout", rollout = new { releaseId = two.Id } });
        rollout.Notes[0].ShouldStartWith("Checked before it goes out, whoever sends parameters: A system that exports this report through the host API");
        rollout.Rollback.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Possible.ShouldBeFalse(), x => x.Why.ShouldBe("This rollout has not been applied, so there is nothing to roll back."), x => x.Version.ShouldBe("2"));
    }

    [Fact]
    public async Task A_rollout_is_taken_back_to_what_plans_had_published_and_what_it_added_stays_unless_removed()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var report = await ReportSomeLack(client);
        var one = await Uploaded(client, report.Name, Rdl(Parameter("Year", "Integer", "2026")), "1");
        var two = await Uploaded(client, report.Name, Rdl(Parameter("Year", "Integer", "2027")), "2");

        // Release 1 goes to the customers that have the report; release 2 then goes to everyone.
        await Applied(client, await Create(client, new { kind = "Rollout", rollout = new { releaseId = one.Id, target = "CustomersWithIt" } }));
        (await Review(client, one.Id)).CustomersOnIt.ShouldBe(report.Customers);
        var second = await Applied(client, await Create(client, new { kind = "Rollout", rollout = new { releaseId = two.Id, target = "EveryCustomer", waveSize = 1000 } }));
        var everyone = second.Steps.Count(x => x.Action == "publish-item");
        everyone.ShouldBeGreaterThan(report.Customers);
        ((await Review(client, one.Id)).CustomersOnIt, (await Review(client, two.Id)).CustomersOnIt).ShouldBe((0, everyone));
        second.Rollback.ShouldBe(new PlanRollbackResponse(true, null, report.Name, CatalogKind.PaginatedReport, two.Id, "2", everyone));

        // A plan that is not a rollout that is over cannot be rolled back.
        var refused = await client.PostAsJsonAsync("/api/plans", new { kind = "Rollback", rollback = new { planId = Guid.NewGuid() } }, Cancel);
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["planId"].ShouldBe(["No such plan."]);

        // Asked to remove what the rollout added, the plan says so step by step and counts as removing something.
        var removing = await Create(client, new { kind = "Rollback", rollback = new { planId = second.Plan.Id, removeAdded = true } });
        (removing.Destructive, removing.Steps.Count(x => x.Action == "delete-item")).ShouldBe((everyone - report.Customers, everyone - report.Customers));
        (await client.DeleteAsync($"/api/plans/{removing.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // By default it removes nothing: those that had release 1 get it back, those that got the report new keep it.
        var rollback = await Create(client, new { kind = "Rollback", rollback = new { planId = second.Plan.Id } });
        (rollback.Plan.Kind, rollback.Plan.Title, rollback.Destructive).ShouldBe(
            (PlanKind.Rollback, $"Roll back {report.Name} 2 for {report.Customers} customers", 0));
        rollback.Steps.Where(x => x.Action == "publish-item").ShouldAllBe(x => x.Summary.Contains("release 1"));
        rollback.Steps.Count(x => x.Action == "publish-item").ShouldBe(report.Customers);
        rollback.Notes.ShouldContain(x => x.Contains("got this report for the first time through the rollout. It is left in place"));
        rollback.Rollback.ShouldBeNull("only a rollout is rolled back");

        await Applied(client, rollback);

        ((await Review(client, one.Id)).CustomersOnIt, (await Review(client, two.Id)).CustomersOnIt).ShouldBe((report.Customers, everyone - report.Customers));

        // Taken back once, there is nothing left of it to take back for those customers.
        var again = await Create(client, new { kind = "Rollback", rollback = new { planId = second.Plan.Id, removeAdded = true } });
        again.Steps.ShouldAllBe(x => x.Action == "delete-item");
    }
}
