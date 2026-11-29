using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Alerts;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Data;
using PbiOps.Server.Alerts;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Hosting;

public sealed class AlertMessageTests
{
    [Fact]
    public void One_import_gives_at_most_one_message_per_topic_and_a_long_list_is_cut_short()
    {
        var opened = Enumerable.Range(1, 14)
            .Select(i => new OpenedFinding(FindingRules.RefreshFailed, $"Customer {i:00}", "Sales", "The last refresh failed."))
            .Append(new OpenedFinding(FindingRules.MissingStandard, "Contoso", "Invoice", "Invoice is missing."))
            .Append(new OpenedFinding(FindingRules.NoConnection, "Contoso", "Contoso", "No connection."))
            .Append(new OpenedFinding(FindingRules.ImportStepFailed, null, "Import: Refresh", "Microsoft answered 500."))
            // Housekeeping and what this sign-in cannot see are not news worth an alert.
            .Append(new OpenedFinding(FindingRules.UnseenDataSource, "Contoso", "Sales", "Not listed."))
            .Append(new OpenedFinding(FindingRules.PackNotGiven, "Contoso", "Premium", "Not given."));

        var messages = AlertMessages.FindingsOpened(opened);

        messages.Select(x => x.Topic).ShouldBe([AlertTopics.RefreshFailed, AlertTopics.Drift, AlertTopics.ImportFailed]);
        var refresh = messages[0];
        (refresh.Title, refresh.Link, refresh.Lines.Count).ShouldBe(("14 refreshes failed", "/refresh", AlertMessages.MostLines));
        refresh.Lines[0].ShouldBe("Customer 01, Sales: The last refresh failed.");
        refresh.Lines[^1].ShouldBe("And 5 more.");

        var drift = messages[1];
        (drift.Title, drift.Link).ShouldBe(("A customer drifted from what it should have", "/findings"));
        drift.Lines.ShouldBe(["Contoso, No connection. No connection.", "Contoso, Expected items missing. Invoice is missing."]);
        messages[2].Lines.ShouldBe(["Import: Refresh: Microsoft answered 500."]);

        AlertMessages.FindingsOpened([new OpenedFinding(FindingRules.RefreshFailed, "Contoso", "Sales", "x")]).Single().Title.ShouldBe("A refresh failed");
        AlertMessages.FindingsOpened([]).ShouldBeEmpty();
    }

    [Fact]
    public void A_failed_plan_says_how_many_steps_failed_and_which()
    {
        var id = Guid.NewGuid();
        var message = AlertMessages.PlanFailed(id, "Roll out Invoice v4", 12, ["Contoso, Publish Invoice: Power BI answered 403."], "A step failed.");

        (message.Topic, message.Title, message.Link).ShouldBe((AlertTopics.PlanFailed, "A plan failed: Roll out Invoice v4", $"/changes/{id}"));
        message.Lines.ShouldBe(["1 of 12 steps failed.", "A step failed.", "Contoso, Publish Invoice: Power BI answered 403."]);
    }

    [Theory]
    [InlineData("https://prod-12.westeurope.logic.azure.com:443/workflows/abc/triggers/manual/paths/invoke?sig=x", null)]
    [InlineData("https://default1234.ab.environment.api.powerplatform.com:443/powerautomate/automations/direct/workflows/abc", null)]
    [InlineData("https://example.webhook.office.com/webhookb2/abc", null)]
    [InlineData("http://prod-12.westeurope.logic.azure.com/workflows/abc", "The address must start with https://.")]
    [InlineData("https://hooks.example.test/teams", "That is not an address Teams gives out. In Teams, add the workflow \"Post to a channel when a webhook request is received\" to the channel and paste the address it shows.")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/groups", "That is not an address Teams gives out. In Teams, add the workflow \"Post to a channel when a webhook request is received\" to the channel and paste the address it shows.")]
    [InlineData("https://logic.azure.com.example.test/workflows/abc", "That is not an address Teams gives out. In Teams, add the workflow \"Post to a channel when a webhook request is received\" to the channel and paste the address it shows.")]
    [InlineData("https://prod-12.westeurope.logic.azure.com/", "Paste the whole address, including the part after the host name.")]
    [InlineData("teams", "Paste the whole address Teams gave for the channel's workflow.")]
    public void Only_the_addresses_Teams_gives_out_are_posted_to(string address, string? problem) =>
        TeamsAddresses.Validate(address).ShouldBe(problem);

    [Fact]
    public void A_link_is_made_from_the_servers_own_address_when_it_is_known()
    {
        new AlertOptions(AlertOptions.ParsePublicUrl("https://fleet.example.test/pbi"), TimeSpan.FromSeconds(1)).LinkTo("/refresh")
            .ShouldBe("https://fleet.example.test/pbi/refresh");
        new AlertOptions(null, TimeSpan.FromSeconds(1)).LinkTo("/refresh").ShouldBeNull();
        AlertOptions.ParsePublicUrl("ftp://fleet.example.test").ShouldBeNull();
    }
}

[Collection(PostgresCollection.Name)]
public sealed class AlertTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string TeamsAddress = "https://prod-12.westeurope.logic.azure.com:443/workflows/0a1b/triggers/manual/paths/invoke?sig=secret-part";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The Teams workflow on the receiving end: it keeps what it was sent and answers as told.</summary>
    private sealed class Teams : HttpMessageHandler
    {
        public ConcurrentQueue<(Uri Url, string Body)> Received { get; } = new();

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.Accepted;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received.Enqueue((request.RequestUri!, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Answer);
        }

        /// <summary>The title and lines of every card received, once the condition holds.</summary>
        public async Task<List<(string Title, List<string> Lines, string? Link)>> Cards(Func<List<(string Title, List<string> Lines, string? Link)>, bool> until)
        {
            for (var attempt = 0; attempt < 300; attempt++)
            {
                var cards = Received.Select(x => Read(x.Body)).ToList();
                if (until(cards)) return cards;
                await Task.Delay(100, Cancel);
            }

            throw new TimeoutException($"The cards did not arrive. Got: {string.Join(", ", Received.Select(x => Read(x.Body).Title))}");
        }

        private static (string Title, List<string> Lines, string? Link) Read(string body)
        {
            var card = JsonNode.Parse(body)!["attachments"]![0]!["content"]!;
            var texts = card["body"]!.AsArray().Select(x => (string)x!["text"]!).ToList();
            return (texts[0], texts.Skip(1).ToList(), (string?)card["actions"]?[0]?["url"]);
        }
    }

    private sealed class Mailbox : IEmailSender
    {
        public ConcurrentQueue<EmailMessage> Sent { get; } = new();

        public string? Refuse { get; set; }

        public bool Configured => true;

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (Refuse is not null) throw new EmailFailedException(Refuse);
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    private static async Task<HttpClient> Owner(FleetServerFactory factory, bool demoFleet = false)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        // What is made here belongs to a tenant, so there is always one.
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        if (!demoFleet) return client;

        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Imported(client);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task Imported(HttpClient client)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) return;
            await Task.Delay(100, Cancel);
        }
    }

    private static async Task<AlertResponse> Add(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/alerts", request, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<AlertResponse>(Json, Cancel))!;
    }

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    private static async Task<List<AlertDeliveryResponse>> Deliveries(HttpClient client, Guid id, Func<List<AlertDeliveryResponse>, bool> until)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var deliveries = await Get<List<AlertDeliveryResponse>>(client, $"/api/alerts/{id}/deliveries");
            if (until(deliveries)) return deliveries;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The deliveries did not get there.");
    }

    [Fact]
    public async Task A_test_reaches_the_Teams_channel_as_a_card_and_the_address_is_kept_like_a_secret()
    {
        var teams = new Teams();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            WebhookNetwork = teams,
            Settings = { ["PublicUrl"] = "https://fleet.example.test" },
        };
        using var owner = await Owner(factory);

        var alert = await Add(owner, new { name = "Ops channel", channel = "Teams", address = TeamsAddress, topics = new[] { AlertTopics.PlanFailed } });
        (alert.Channel, alert.Where).ShouldBe((AlertChannel.Teams, "prod-12.westeurope.logic.azure.com"));
        alert.Topics.ShouldBe([AlertTopics.PlanFailed]);

        (await owner.PostAsync($"/api/alerts/{alert.Id}/test", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var card = (await teams.Cards(x => x.Count == 1)).Single();
        teams.Received.Single().Url.ShouldBe(new Uri(TeamsAddress));
        card.Title.ShouldBe("A test from PBI-Ops");
        card.Lines.ShouldBe(["owner@example.com sent this to check that \"Ops channel\" arrives. Nothing is wrong."]);
        card.Link.ShouldBe("https://fleet.example.test/alerts");

        var delivery = (await Deliveries(owner, alert.Id, x => x is [{ State: "sent" }])).Single();
        (delivery.Topic, delivery.Attempts).ShouldBe((AlertTopics.Test, 1));

        // Whoever has the address can post to the channel, so it is stored encrypted and never shown again.
        (await owner.GetStringAsync("/api/alerts", Cancel)).ShouldNotContain("secret-part");
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<FleetDbContext>().Alerts.AsNoTracking().SingleAsync(Cancel)).ProtectedAddress!.ShouldNotContain("secret-part");
    }

    [Fact]
    public async Task A_message_Teams_does_not_take_is_tried_again_later_and_says_why()
    {
        var teams = new Teams { Answer = HttpStatusCode.NotFound };
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = teams };
        using var owner = await Owner(factory);
        var alert = await Add(owner, new { name = "Ops", channel = "Teams", address = TeamsAddress, topics = new[] { AlertTopics.Drift } });

        await owner.PostAsync($"/api/alerts/{alert.Id}/test", null, Cancel);
        var delivery = (await Deliveries(owner, alert.Id, x => x is [{ Attempts: 1 }])).Single();

        (delivery.State, delivery.NextAttemptAt.HasValue).ShouldBe(("waiting", true));
        delivery.Error.ShouldBe("Teams answered 404. The workflow may have been switched off or removed; give the alert a new address.");
        (await Get<AlertListResponse>(owner, "/api/alerts")).Alerts.Single().LastError.ShouldBe(delivery.Error);
    }

    [Fact]
    public async Task What_an_alert_is_given_is_checked_and_viewers_may_look_but_not_change()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = new Teams(), Email = new Mailbox() };
        using var owner = await Owner(factory);

        async Task<IDictionary<string, string[]>> Refused(object request)
        {
            var response = await owner.PostAsJsonAsync("/api/alerts", request, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused(new { name = "", channel = "Email", recipients = new[] { "ops@example.com" }, topics = new[] { AlertTopics.Drift } })).Keys.ShouldBe(["name"]);
        (await Refused(new { name = "Ops", channel = "Email", recipients = new[] { "ops@example.com" }, topics = Array.Empty<string>() }))["topics"]
            .ShouldBe(["Choose at least one thing to be told about."]);
        (await Refused(new { name = "Ops", channel = "Email", recipients = new[] { "ops@example.com" }, topics = new[] { "made-up" } })).Keys.ShouldBe(["topics"]);
        (await Refused(new { name = "Ops", channel = "Email", recipients = new[] { "not an address" }, topics = new[] { AlertTopics.Drift } }))["recipients"]
            .ShouldBe(["\"not an address\" is not an email address."]);
        (await Refused(new { name = "Ops", channel = "Teams", address = "https://hooks.example.test/x", topics = new[] { AlertTopics.Drift } })).Keys.ShouldBe(["address"]);
        (await Refused(new { name = "Ops", topics = new[] { AlertTopics.Drift } }))["channel"].ShouldBe(["Say whether it goes to Teams or by email."]);

        var alert = await Add(owner, new { name = "Ops", channel = "Teams", address = TeamsAddress, topics = new[] { AlertTopics.Drift } });

        // A change may leave the address out to keep it, but cannot move the alert to email.
        var changed = await owner.PutAsJsonAsync($"/api/alerts/{alert.Id}", new { name = "Ops room", topics = new[] { AlertTopics.Drift, AlertTopics.PlanFailed } }, Cancel);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Cancel));
        var kept = (await changed.Content.ReadFromJsonAsync<AlertResponse>(Json, Cancel))!;
        (kept.Name, kept.Where, kept.Topics.Count).ShouldBe(("Ops room", "prod-12.westeurope.logic.azure.com", 2));
        (await owner.PutAsJsonAsync($"/api/alerts/{alert.Id}", new { name = "Ops", channel = "Email", recipients = new[] { "a@example.com" }, topics = new[] { AlertTopics.Drift } }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await owner.PostAsJsonAsync("/api/operators", new { email = "viewer@example.com", role = "Viewer", password = "a first long password" }, Cancel);
        using var viewer = factory.CreateClient();
        await viewer.PostAsJsonAsync("/api/session", new SignInRequest("viewer@example.com", "a first long password"), Cancel);
        (await Get<AlertListResponse>(viewer, "/api/alerts")).Alerts.Count.ShouldBe(1);
        (await viewer.PostAsJsonAsync("/api/alerts", new { name = "Mine", channel = "Email", recipients = new[] { "a@example.com" }, topics = new[] { AlertTopics.Drift } }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.DeleteAsync($"/api/alerts/{alert.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync("/api/alerts", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await owner.DeleteAsync($"/api/alerts/{alert.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Get<AlertListResponse>(owner, "/api/alerts")).Alerts.ShouldBeEmpty();
    }

    [Fact]
    public async Task What_newly_goes_wrong_in_the_fleet_is_told_once_to_the_alerts_that_asked()
    {
        var teams = new Teams();
        var mailbox = new Mailbox();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = teams, Email = mailbox };
        using var owner = await Owner(factory, demoFleet: true);
        await Add(owner, new { name = "Ops", channel = "Teams", address = TeamsAddress, topics = new[] { AlertTopics.Drift, AlertTopics.PlanFailed } });
        await Add(owner, new { name = "Lead", channel = "Email", recipients = new[] { "lead@example.com", "second@example.com" }, topics = new[] { AlertTopics.Drift } });

        // A new customer starts without reports: news to both, once.
        var created = await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Newco" } }, Cancel);
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        (await owner.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var cards = await teams.Cards(x => x.Exists(c => c.Lines.Exists(l => l.StartsWith("Newco, No reports"))));
        var drift = cards.Single(x => x.Lines.Exists(l => l.StartsWith("Newco, ")));
        drift.Title.ShouldBe("A customer drifted from what it should have");
        // Without the server's own address there is no link to give.
        drift.Link.ShouldBeNull();
        // A plan that succeeded is no alert.
        cards.ShouldNotContain(x => x.Title.StartsWith("A plan failed"));

        for (var attempt = 0; attempt < 100 && mailbox.Sent.IsEmpty; attempt++) await Task.Delay(100, Cancel);
        var mail = mailbox.Sent.ShouldHaveSingleItem();
        (mail.Subject, mail.To.Count).ShouldBe(("PBI-Ops: A customer drifted from what it should have", 2));
        mail.Body.ShouldContain("- Newco, No reports.");
        mail.Body.ShouldContain("This is the alert \"Lead\" of PBI-Ops.");

        // Read again with nothing new: nothing more is said.
        var before = teams.Received.Count;
        (await owner.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Task.Delay(200, Cancel);
        await Imported(owner);
        await Task.Delay(500, Cancel);
        teams.Received.Count.ShouldBe(before);
        mailbox.Sent.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_plan_that_fails_is_told_with_the_steps_that_failed()
    {
        var teams = new Teams();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = teams };
        using var owner = await Owner(factory, demoFleet: true);
        await Add(owner, new { name = "Ops", channel = "Teams", address = TeamsAddress, topics = new[] { AlertTopics.PlanFailed } });
        var created = await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Newco" } }, Cancel);
        var planId = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!.Plan.Id;

        // The plan is made to fail as the engine would leave it: its first step failed, the rest skipped.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var plan = await db.ChangePlans.Include(x => x.Steps).SingleAsync(x => x.Id == planId, Cancel);
            var now = DateTimeOffset.UtcNow;
            plan.Start(now);
            plan.Steps[0].Begin(now);
            plan.Steps[0].Fail("Power BI answered 403.", now);
            plan.Fail("A step failed. Continue to try it again.", now);
            await db.SaveChangesAsync(Cancel);
            await scope.ServiceProvider.GetRequiredService<FleetEvents>().PlanFinishedAsync(planId, Cancel);
        }

        var card = (await teams.Cards(x => x.Count == 1)).Single();
        card.Title.ShouldBe("A plan failed: Onboard Newco");
        card.Lines[0].ShouldMatch(@"^1 of \d+ steps failed\.$");
        card.Lines[1].ShouldBe("A step failed. Continue to try it again.");
        card.Lines[2].ShouldEndWith(": Power BI answered 403.");
    }
}
