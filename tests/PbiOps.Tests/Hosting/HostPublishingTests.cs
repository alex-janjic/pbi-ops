using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Hosting;

/// <summary>
/// A build pipeline delivers a report without anyone opening PBI-Ops: it uploads the file as a release,
/// writes a rollout of it, starts it and waits for it, all with an API key. The rules that hold on the
/// Changes screen hold here too, because both start a plan the same way.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class HostPublishingTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The owner, signed in, with the demo UAT fleet imported and customers confirmed.</summary>
    private static async Task<HttpClient> Owner(FleetServerFactory factory)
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

    private static async Task<HttpClient> Key(FleetServerFactory factory, HttpClient owner, string name, string scope)
    {
        var created = await (await owner.PostAsJsonAsync("/api/keys", new { name, scope }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created!.Secret);
        return client;
    }

    private static Task<HttpResponseMessage> Upload(HttpClient client, string fileName, byte[] content, string? name = null, string? version = null)
    {
        var query = $"fileName={Uri.EscapeDataString(fileName)}"
            + (name is null ? "" : $"&name={Uri.EscapeDataString(name)}") + (version is null ? "" : $"&version={Uri.EscapeDataString(version)}");
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync($"/api/v1/releases?{query}", body, Cancel);
    }

    /// <summary>A standard paginated report that some customers lack.</summary>
    private static async Task<CatalogItemResponse> StandardReport(HttpClient owner)
    {
        var catalog = (await owner.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;
        return catalog.Items.First(x => x.IsStandard && x.Kind == CatalogKind.PaginatedReport && x.Customers < catalog.PopulatedCustomers);
    }

    private static async Task<HostRolloutResponse> Rollout(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/v1/rollouts", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<HostRolloutResponse>(Json, Cancel))!;
    }

    private static async Task<HostPlanResponse> WaitUntilStopped(HttpClient client, Guid id)
    {
        for (var attempt = 0; attempt < 900; attempt++)
        {
            var plan = (await client.GetFromJsonAsync<HostPlanResponse>($"/api/v1/plans/{id}", Json, Cancel))!;
            if (plan.Status != PlanStatus.Running) return plan;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The plan did not stop.");
    }

    [Fact]
    public async Task A_pipeline_uploads_a_release_writes_a_rollout_and_starts_it_with_a_key()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        using var reader = await Key(factory, owner, "dashboard", "Read");
        using var pipeline = await Key(factory, owner, "release pipeline", "Manage");
        var item = await StandardReport(owner);

        // A key that only reads can look, not upload or start anything.
        (await Upload(reader, $"{item.Name}.rdl", Rdl)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var uploaded = await Upload(pipeline, $"{item.Name}.rdl", Rdl, version: "2.0");
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created);
        var release = (await uploaded.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        uploaded.Headers.Location!.OriginalString.ShouldBe($"/api/v1/releases/{release.Id}");
        (release.Name, release.Kind, release.Version, release.UploadedBy, release.Latest).ShouldBe((item.Name, CatalogKind.PaginatedReport, "2.0", "key: release pipeline", true));

        // The same release, the same rules: the screens see it, and a version cannot be uploaded twice.
        (await owner.GetFromJsonAsync<ReleaseListResponse>("/api/releases", Json, Cancel))!.Releases.ShouldHaveSingleItem().Id.ShouldBe(release.Id);
        (await Upload(pipeline, $"{item.Name}.rdl", Rdl, version: "2.0")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Upload(pipeline, "notes.txt", Rdl)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var listed = (await reader.GetFromJsonAsync<ReleaseListResponse>($"/api/v1/releases?name={Uri.EscapeDataString(item.Name)}", Json, Cancel))!;
        listed.Releases.ShouldHaveSingleItem().Id.ShouldBe(release.Id);
        var detail = (await reader.GetFromJsonAsync<ReleaseDetailResponse>($"/api/v1/releases/{release.Id}", Json, Cancel))!;
        (detail.Release.Id, detail.Contents.Readable).ShouldBe((release.Id, true));
        detail.Checks.ShouldNotBeEmpty();

        // Written but not started: it waits for someone to apply it.
        (await reader.PostAsJsonAsync("/api/v1/rollouts", new { releaseId = release.Id }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var written = await Rollout(pipeline, new { releaseId = release.Id });
        (written.Applied, written.NotApplied).ShouldBe((false, null));
        var plan = written.Plan;
        (plan.Kind, plan.Status, plan.CreatedBy, plan.Customers, plan.Pending, plan.CanApply).ShouldBe(
            (PlanKind.Rollout, PlanStatus.Draft, "key: release pipeline", item.Customers, plan.Steps, true));
        plan.Title.ShouldBe($"Roll out {item.Name} 2.0 to {item.Customers} customers");
        (plan.Locked, plan.ConfirmationText).ShouldBe((false, null));

        // The plan is the same plan on the Changes screen.
        var onScreen = (await owner.GetFromJsonAsync<PlanResponse>($"/api/plans/{plan.Id}", Json, Cancel))!;
        (onScreen.Plan.CreatedBy, onScreen.Plan.Steps).ShouldBe(("key: release pipeline", plan.Steps));

        (await reader.PostAsync($"/api/v1/plans/{plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var applied = await pipeline.PostAsync($"/api/v1/plans/{plan.Id}/apply", null, Cancel);
        applied.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await applied.Content.ReadFromJsonAsync<HostPlanResponse>(Json, Cancel))!.Status.ShouldBeOneOf(PlanStatus.Running, PlanStatus.Succeeded);

        var done = await WaitUntilStopped(reader, plan.Id);
        (done.Status, done.Done, done.Failed, done.Pending).ShouldBe((PlanStatus.Succeeded, done.Steps, 0, 0));

        // A plan that has run cannot be started again.
        var again = await pipeline.PostAsync($"/api/v1/plans/{plan.Id}/apply", null, Cancel);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("This plan cannot be started.");
    }

    [Fact]
    public async Task A_rollout_applied_as_it_is_written_stops_after_its_first_wave_for_a_person()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        using var pipeline = await Key(factory, owner, "release pipeline", "Manage");
        var item = await StandardReport(owner);
        var release = (await (await Upload(pipeline, $"{item.Name}.rdl", Rdl)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        release.Version.ShouldBe("1");

        var started = await Rollout(pipeline, new
        {
            releaseId = release.Id, target = "EveryCustomer", firstWave = 2, waveSize = 20, pauseAfterFirstWave = true, apply = true,
        });
        (started.Applied, started.NotApplied).ShouldBe((true, null));
        started.Plan.Customers.ShouldBe(DemoFleet.UatCustomerCount);
        started.Plan.Waves.ShouldBe(4);

        var paused = await WaitUntilStopped(pipeline, started.Plan.Id);
        (paused.Status, paused.Detail, paused.CanContinue).ShouldBe((PlanStatus.Paused, "The first wave is done. Check it, then continue with the rest.", true));
        paused.Done.ShouldBeGreaterThan(0);
        (paused.Failed, paused.Pending).ShouldBe((0, paused.Steps - paused.Done));

        // Continuing is a person's decision, on the plan's page: the host API has no way to do it, and applying again is refused.
        (await pipeline.PostAsync($"/api/v1/plans/{started.Plan.Id}/continue", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pipeline.PostAsync($"/api/v1/plans/{started.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_rollout_from_a_pipeline_that_needs_a_second_person_waits_for_one()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        using var pipeline = await Key(factory, owner, "release pipeline", "Manage");
        (await owner.PutAsJsonAsync("/api/operators/approval", new { approval = "EveryPlan" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var item = await StandardReport(owner);
        var release = (await (await Upload(pipeline, $"{item.Name}.rdl", Rdl)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;

        // Asked to apply as it is written, the rollout is written and left waiting, with the reason.
        var written = await Rollout(pipeline, new { releaseId = release.Id, apply = true });
        (written.Applied, written.Plan.Status, written.Plan.CanApply).ShouldBe((false, PlanStatus.Draft, false));
        written.NotApplied.ShouldNotBeNull();
        written.NotApplied.ShouldContain("Every plan needs a second person before it is applied.");
        (await pipeline.PostAsync($"/api/v1/plans/{written.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // A person approves it: the key wrote it, so any operator or owner may. Then the pipeline can start it.
        (await owner.PostAsync($"/api/plans/{written.Plan.Id}/approve", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await pipeline.PostAsync($"/api/v1/plans/{written.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await WaitUntilStopped(pipeline, written.Plan.Id)).Status.ShouldBe(PlanStatus.Succeeded);
    }

    [Fact]
    public async Task A_rollout_that_cannot_be_written_says_why()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        using var pipeline = await Key(factory, owner, "release pipeline", "Manage");
        var item = await StandardReport(owner);
        var release = (await (await Upload(pipeline, $"{item.Name}.rdl", Rdl)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;

        var none = await pipeline.PostAsJsonAsync("/api/v1/rollouts", new { }, Cancel);
        none.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await none.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["releaseId"].ShouldBe(["Say which release to roll out."]);

        (await pipeline.PostAsJsonAsync("/api/v1/rollouts", new { releaseId = Guid.NewGuid() }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await pipeline.PostAsJsonAsync("/api/v1/rollouts", new { releaseId = release.Id, customer = "nobody-at-all" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pipeline.GetAsync($"/api/v1/plans/{Guid.NewGuid()}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pipeline.PostAsync($"/api/v1/plans/{Guid.NewGuid()}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // One customer, named as the host names it.
        var customers = (await pipeline.GetFromJsonAsync<List<HostCustomerResponse>>("/api/v1/customers", Json, Cancel))!;
        var one = await Rollout(pipeline, new { releaseId = release.Id, customer = customers[0].Name.ToUpperInvariant(), target = "EveryCustomer" });
        one.Plan.Customers.ShouldBe(1);
    }

    [Fact]
    public async Task On_a_read_only_connection_a_key_is_refused_exactly_as_a_person_is()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        using var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var pipeline = await Key(factory, owner, "release pipeline", "Manage");

        Guid planId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var connection = await db.Connections.SingleAsync(Cancel);
            var plan = ChangePlan.Create(
                connection.Id, PlanKind.Onboard,
                new PlanDraft("Onboard Newco", [new StepDraft(new CreateWorkspace("ACME-PROD-Newco", Guid.NewGuid(), "capacity"), null, "Newco")], []),
                "owner@example.com", DateTimeOffset.UtcNow);
            db.ChangePlans.Add(plan);
            await db.SaveChangesAsync(Cancel);
            planId = plan.Id;
        }

        var read = (await pipeline.GetFromJsonAsync<HostPlanResponse>($"/api/v1/plans/{planId}", Json, Cancel))!;
        (read.Locked, read.CanApply).ShouldBe((true, false));
        read.LockReason.ShouldStartWith("This connection is read-only.");

        async Task<int> RequestsToMicrosoft()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.CountAsync(Cancel);
        }

        var before = await RequestsToMicrosoft();
        var byPerson = await owner.PostAsync($"/api/plans/{planId}/apply", null, Cancel);
        var byKey = await pipeline.PostAsJsonAsync($"/api/v1/plans/{planId}/apply", new { confirm = "ACME-PROD-Newco" }, Cancel);
        byKey.StatusCode.ShouldBe(HttpStatusCode.Locked);
        byPerson.StatusCode.ShouldBe(HttpStatusCode.Locked);
        var person = (await byPerson.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        var key = (await byKey.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        (key.Title, key.Detail).ShouldBe((person.Title, person.Detail));
        key.Title.ShouldBe("Applying changes is locked.");

        // Nothing moved, and nothing was asked of Microsoft to refuse it.
        await Task.Delay(300, Cancel);
        (await pipeline.GetFromJsonAsync<HostPlanResponse>($"/api/v1/plans/{planId}", Json, Cancel))!.Status.ShouldBe(PlanStatus.Draft);
        (await RequestsToMicrosoft()).ShouldBe(before);
    }
}
