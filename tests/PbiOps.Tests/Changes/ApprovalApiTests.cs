using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Alerts;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Changes;

[Collection(PostgresCollection.Name)]
public sealed class ApprovalApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string Password = "a first long password";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class Teams : HttpMessageHandler
    {
        public ConcurrentQueue<string> Received { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }

    private static async Task<HttpClient> Owner(FleetServerFactory factory)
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

    private static async Task<HttpClient> Member(FleetServerFactory factory, HttpClient owner, string email, string role)
    {
        (await owner.PostAsJsonAsync("/api/operators", new { email, role, password = Password }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/session", new SignInRequest(email, Password), Cancel)).IsSuccessStatusCode.ShouldBeTrue();
        return client;
    }

    private static async Task<PlanResponse> Write(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/plans", request, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

    private static async Task<ProblemDetails> Problem(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
    }

    [Fact]
    public async Task A_plan_that_removes_something_waits_for_someone_other_than_its_writer()
    {
        var teams = new Teams();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = teams };
        using var owner = await Owner(factory);
        using var second = await Member(factory, owner, "second@example.com", "Operator");
        using var viewer = await Member(factory, owner, "viewer@example.com", "Viewer");
        await owner.PostAsJsonAsync("/api/alerts", new
        {
            name = "Ops",
            channel = "Teams",
            address = "https://prod-12.westeurope.logic.azure.com/workflows/abc",
            topics = new[] { AlertTopics.ApprovalWanted },
        }, Cancel);

        // Off by default: nothing changes for an installation that never chose.
        var team = (await owner.GetFromJsonAsync<TeamResponse>("/api/operators", Json, Cancel))!;
        (team.Approval, team.Approvers).ShouldBe((ApprovalRule.Off, 2));
        (await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "RemovingPlans" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await second.PutAsJsonAsync("/api/operators/approval", new { approval = "Off" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // A plan that adds and removes nothing goes ahead alone.
        var onboard = await Write(owner, new { kind = "Onboard", onboard = new { name = "Newco" } });
        (onboard.Approval, onboard.CanApply).ShouldBe((null, true));

        var customers = (await owner.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;
        var offboard = await Write(owner, new { kind = "Offboard", customerId = customers[0].Id });
        offboard.Approval.ShouldNotBeNull();
        (offboard.Approval.Waiting, offboard.CanApply, offboard.Approval.ApprovedBy).ShouldBe((true, false, null));
        offboard.Approval.Why.ShouldStartWith("It removes something");

        // Whoever can approve hears about it.
        for (var attempt = 0; attempt < 100 && teams.Received.IsEmpty; attempt++) await Task.Delay(100, Cancel);
        teams.Received.ShouldHaveSingleItem().ShouldContain($"A plan waits for a second person: {offboard.Plan.Title}");

        var id = offboard.Plan.Id;
        (await Problem(await owner.PostAsync($"/api/plans/{id}/apply", null, Cancel), HttpStatusCode.Conflict)).Title.ShouldBe("This plan waits for a second person.");
        (await Problem(await owner.PostAsync($"/api/plans/{id}/approve", null, Cancel), HttpStatusCode.Conflict)).Detail
            .ShouldBe("You wrote this plan. Someone else on the team has to approve it.");
        (await viewer.PostAsync($"/api/plans/{id}/approve", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var approved = await second.PostAsync($"/api/plans/{id}/approve", null, Cancel);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Cancel));
        var plan = (await approved.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        (plan.Approval!.Waiting, plan.Approval.ApprovedBy, plan.CanApply).ShouldBe((false, "second@example.com", true));
        (await Problem(await second.PostAsync($"/api/plans/{id}/approve", null, Cancel), HttpStatusCode.Conflict)).Detail
            .ShouldBe("second@example.com approved it already.");

        // Then its writer, or anyone who may change things, applies it.
        (await owner.PostAsync($"/api/plans/{id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task With_every_plan_needing_a_second_person_even_a_harmless_plan_waits()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync());
        using var owner = await Owner(factory);
        await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "EveryPlan" }, Cancel);

        var onboard = await Write(owner, new { kind = "Onboard", onboard = new { name = "Newco" } });

        (onboard.Approval!.Why, onboard.Approval.Waiting).ShouldBe(("Every plan needs a second person before it is applied.", true));
        (await owner.PostAsync($"/api/plans/{onboard.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Turned off again, the same plan goes ahead.
        await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "Off" }, Cancel);
        (await owner.PostAsync($"/api/plans/{onboard.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "Sometimes" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PutAsJsonAsync("/api/operators/approval", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
