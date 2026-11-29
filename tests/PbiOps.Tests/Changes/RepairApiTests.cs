using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Changes;

[Collection(PostgresCollection.Name)]
public sealed class RepairApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> DemoFleetClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) break;
            await Task.Delay(100, Cancel);
        }

        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task<FindingsResponse> Findings(HttpClient client) =>
        (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!;

    private static async Task<PlanResponse> WaitUntilStopped(HttpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 900; attempt++)
        {
            var plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{id}", Json, Cancel))!;
            if (plan.Plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    [Theory]
    [InlineData("GET", "/api/fleet/binding")]
    [InlineData("PUT", "/api/fleet/binding")]
    public async Task The_binding_rule_needs_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "PUT") request.Content = JsonContent.Create(new { });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Failed_refreshes_and_switched_off_schedules_are_repaired_in_the_demo_fleet_and_their_findings_go_away()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var before = await Findings(client);
        var broken = before.Findings.Where(x => x.Rule is FindingRules.RefreshFailed or FindingRules.ScheduleOff).ToList();
        broken.ShouldContain(x => x.Rule == FindingRules.RefreshFailed);
        broken.ShouldContain(x => x.Rule == FindingRules.ScheduleOff);

        var created = await client.PostAsJsonAsync("/api/plans", new { kind = "Repair", repair = new { rules = new[] { FindingRules.RefreshFailed, FindingRules.ScheduleOff } } }, Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;

        (plan.Plan.Kind, plan.Destructive, plan.Steps.Count).ShouldBe((PlanKind.Repair, 0, broken.Count));
        plan.Steps.Count(x => x.Action == "refresh-model").ShouldBe(broken.Count(x => x.Rule == FindingRules.RefreshFailed));
        plan.Steps.Count(x => x.Action == "enable-refresh-schedule").ShouldBe(broken.Count(x => x.Rule == FindingRules.ScheduleOff));
        plan.Steps.ShouldAllBe(x => x.Customer != null);

        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await WaitUntilStopped(client, plan.Plan.Id)).Plan.Status.ShouldBe(PlanStatus.Succeeded);

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var after = await Findings(client);
            if (!after.Findings.Any(x => x.Rule is FindingRules.RefreshFailed or FindingRules.ScheduleOff))
            {
                // Nothing else changed: what a repair does not touch is still found.
                after.Findings.Count(x => x.Rule == FindingRules.MissingStandard).ShouldBe(before.Findings.Count(x => x.Rule == FindingRules.MissingStandard));
                return;
            }

            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The findings were still there after the repair and the import that follows it.");
    }

    [Fact]
    public async Task What_cannot_be_repaired_is_refused_with_the_reason()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);

        async Task<IDictionary<string, string[]>> Refused(object body)
        {
            var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused(new { kind = "Repair", repair = new { rules = new[] { FindingRules.NoReports } } }))["rules"][0].ShouldContain("needs a person");
        // No report has a release yet, so a missing report cannot be published.
        (await Refused(new { kind = "Repair", repair = new { rules = new[] { FindingRules.MissingStandard } } }))["rules"][0].ShouldStartWith("Nothing can be repaired yet");
        // One demo customer's models read from a connection that was never created, and it has no other to point them at.
        (await Refused(new { kind = "Rebind" }))["customerId"][0].ShouldStartWith("Nothing can be pointed anywhere: no connection was found for ");
        (await Refused(new { kind = "Repair", customerId = Guid.NewGuid() })).Keys.ShouldBe(["customerId"]);
    }

    [Fact]
    public async Task Which_connection_reports_read_through_is_worked_out_and_can_be_ruled_and_unruled()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);

        var worked = (await client.GetFromJsonAsync<BindingResponse>("/api/fleet/binding", Json, Cancel))!;
        worked.Options.Select(x => x.NamePattern).ShouldBe(["-Warehouse", "-Reports"]);
        worked.Models.ShouldBe(new BindingChoiceResponse("-Warehouse", false));
        worked.Paginated.ShouldBe(new BindingChoiceResponse("-Reports", false));

        (await client.PutAsJsonAsync("/api/fleet/binding", new { paginatedPattern = "-Made-Up" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var ruled = await (await client.PutAsJsonAsync("/api/fleet/binding", new { paginatedPattern = "-Warehouse" }, Cancel)).Content.ReadFromJsonAsync<BindingResponse>(Json, Cancel);
        ruled!.Paginated.ShouldBe(new BindingChoiceResponse("-Warehouse", true));
        ruled.Models.Decided.ShouldBeFalse();
        (await client.GetFromJsonAsync<BindingResponse>("/api/fleet/binding", Json, Cancel))!.Paginated.Decided.ShouldBeTrue();

        // A plan written now follows the ruling.
        var created = await client.PostAsJsonAsync("/api/plans", new { kind = "Rebind", customerId = (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))![0].Id, rebind = new { includePaginated = true } }, Cancel);
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        plan.Steps.ShouldNotBeEmpty();
        plan.Steps.ShouldAllBe(x => x.Action == "bind-to-connection" && x.Summary.EndsWith("-Warehouse."));

        var back = await (await client.PutAsJsonAsync("/api/fleet/binding", new { }, Cancel)).Content.ReadFromJsonAsync<BindingResponse>(Json, Cancel);
        (back!.Models, back.Paginated).ShouldBe((worked.Models, worked.Paginated));
        back.Options.ShouldBe(worked.Options);
    }
}
