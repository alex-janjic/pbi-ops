using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using static PbiOps.Tests.Changes.ReleaseReviewTests;

namespace PbiOps.Tests.Changes;

/// <summary>
/// Two environments built from nothing, through the API: a customer is set up in UAT and then in production,
/// a release goes to UAT first, and is promoted. Each rollout touches one environment only.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class EnvironmentApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly NamingRuleDto Rule = new([new NamingPrefixDto("ACME-PROD-", "PROD"), new NamingPrefixDto("ACME-UAT-", "UAT")]);
    private const string Report = "Monthly-Statement";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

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

    private static async Task<ReleaseResponse> Uploaded(HttpClient client, byte[] content, string version)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await client.PostAsync($"/api/releases?fileName={Report}.rdl&version={version}", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
    }

    private static async Task<PlanResponse> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

    private static async Task<IReadOnlyDictionary<string, string[]>> Refused(HttpClient client, string path, object body, bool put = false)
    {
        var response = put ? await client.PutAsJsonAsync(path, body, Cancel) : await client.PostAsJsonAsync(path, body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors.ToDictionary(x => x.Key, x => x.Value);
    }

    /// <summary>Applies the plan and waits for it and for the import that follows it.</summary>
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

    private static async Task<EnvironmentsResponse> Environments(HttpClient client) =>
        (await client.GetFromJsonAsync<EnvironmentsResponse>("/api/fleet/environments", Json, Cancel))!;

    private static async Task<ReleaseDetailResponse> Review(HttpClient client, Guid id, string? environment = null) =>
        (await client.GetFromJsonAsync<ReleaseDetailResponse>($"/api/releases/{id}{(environment is null ? "" : $"?environment={environment}")}", Json, Cancel))!;

    [Fact]
    public async Task A_customer_is_set_up_in_two_environments_and_a_release_goes_to_one_and_is_promoted_to_the_next()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Empty.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(client);
        (await client.PutAsJsonAsync("/api/customers/rule", Rule, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Before any customer exists there is no environment anyone lives in.
        (await Environments(client)).Environments.ShouldBeEmpty();

        var one = await Uploaded(client, Rdl(Parameter("Year", "Integer", "2026")), "1");
        (await client.PutAsJsonAsync("/api/catalog/decision", new { name = Report, kind = "PaginatedReport", isStandard = true }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The same customer, first in UAT and then in production.
        var access = new[] { new { principal = "ada@contoso.example", kind = "User", role = "Admin" } };
        await Applied(client, await Create(client, new { kind = "Onboard", onboard = new { name = "Contoso", prefix = "ACME-UAT-", addAccess = access } }));
        var second = await Create(client, new { kind = "Onboard", onboard = new { name = "Contoso", prefix = "ACME-PROD-" } });
        second.Plan.Title.ShouldBe("Onboard Contoso in PROD");
        second.Notes.ShouldContain("Contoso is a customer already, in UAT. This sets it up in PROD as well.");
        await Applied(client, second);
        (await Refused(client, "/api/plans", new { kind = "Onboard", onboard = new { name = "Contoso", prefix = "ACME-PROD-" } }))["name"]
            .ShouldBe(["A customer of that name exists already."]);

        var customer = (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!.ShouldHaveSingleItem();
        customer.Environments.ShouldBe(["PROD", "UAT"]);
        var environments = await Environments(client);
        environments.Stated.ShouldBeFalse();
        environments.Environments.ShouldBe([new EnvironmentResponse("UAT", 1), new EnvironmentResponse("PROD", 1)]);

        // A new release has to say where it goes.
        var two = await Uploaded(client, Rdl(Parameter("Year", "Integer", "2027")), "2");
        (await Refused(client, "/api/plans", new { kind = "Rollout", rollout = new { releaseId = two.Id } }))["environment"]
            .ShouldBe(["Say which environment it goes to: UAT, PROD."]);

        var before = await Review(client, two.Id);
        before.Environments!.ShouldBe([new ReleaseEnvironmentResponse("UAT", 1, 1, 0), new ReleaseEnvironmentResponse("PROD", 1, 1, 0)]);
        before.PromoteTo.ShouldBeNull("it has gone nowhere yet, so there is nothing to promote");

        // Straight to production is possible, and the plan says what was skipped.
        var skipping = await Create(client, new { kind = "Rollout", rollout = new { releaseId = two.Id, environment = "PROD" } });
        skipping.Notes[0].ShouldBe(
            "Checked before it goes out, where it has been: No plan has published this release in UAT, which comes before PROD. "
            + "Rolling it out in UAT first shows what it does before it reaches PROD.");
        (await client.DeleteAsync($"/api/plans/{skipping.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // UAT first: only the UAT workspace is touched.
        var uat = await Create(client, new { kind = "Rollout", rollout = new { releaseId = two.Id, environment = "UAT" } });
        uat.Plan.Title.ShouldBe($"Roll out {Report} 2 to 1 customer in UAT");
        uat.Steps.ShouldAllBe(x => x.Summary.Contains("ACME-UAT-Contoso"));
        await Applied(client, uat);

        var after = await Review(client, two.Id);
        after.Environments!.ShouldBe([new ReleaseEnvironmentResponse("UAT", 1, 1, 1), new ReleaseEnvironmentResponse("PROD", 1, 1, 0)]);
        after.PromoteTo.ShouldBe("PROD");
        (await Review(client, two.Id, "PROD")).Checks.Single(x => x.Code == ReleaseChecks.Promotion).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(CheckStatus.Ok), x => x.Text.ShouldBe("A plan published this release to 1 customer in UAT, which comes before PROD."));

        // Promoted: the same release, to the next environment.
        var prod = await Create(client, new { kind = "Rollout", rollout = new { releaseId = two.Id, environment = "PROD" } });
        prod.Notes.ShouldNotContain(x => x.Contains("where it has been"));
        prod.Steps.ShouldAllBe(x => x.Summary.Contains("ACME-PROD-Contoso"));
        await Applied(client, prod);
        var everywhere = await Review(client, two.Id);
        (everywhere.Environments!.Sum(x => x.OnIt), everywhere.PromoteTo, everywhere.CustomersOnIt).ShouldBe((2, null, 2));
        (await Review(client, one.Id)).Environments!.Sum(x => x.OnIt).ShouldBe(0);

        // Rolling back the promotion takes back production only.
        var rollback = await Create(client, new { kind = "Rollback", rollback = new { planId = prod.Plan.Id } });
        rollback.Steps.ShouldAllBe(x => x.Summary.Contains("ACME-PROD-Contoso") && x.Summary.Contains("release 1"));

        // The order is the operator's to state, and only real environments can be put in it.
        var stated = await client.PutAsJsonAsync("/api/fleet/environments", new { order = new[] { "prod", "UAT" } }, Cancel);
        stated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reordered = await Environments(client);
        reordered.Stated.ShouldBeTrue();
        reordered.Environments.Select(x => x.Name).ShouldBe(["PROD", "UAT"]);
        (await Review(client, two.Id)).Environments!.Select(x => x.Name).ShouldBe(["PROD", "UAT"]);
        (await Refused(client, "/api/fleet/environments", new { order = new[] { "UAT", "Staging" } }, put: true))["order"]
            .ShouldBe(["There is no environment called Staging. The naming rule names PROD, UAT."]);
        (await Refused(client, "/api/fleet/environments", new { order = new[] { "UAT", "uat" } }, put: true))["order"].ShouldBe(["Name each environment once."]);
        // Stated as nothing, it is read off the names again.
        (await client.PutAsJsonAsync("/api/fleet/environments", new { order = Array.Empty<string>() }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Environments(client)).ShouldSatisfyAllConditions(x => x.Stated.ShouldBeFalse(), x => x.Environments.Select(e => e.Name).ShouldBe(["UAT", "PROD"]));
    }
}
