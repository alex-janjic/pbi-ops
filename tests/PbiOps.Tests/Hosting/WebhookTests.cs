using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Server.Webhooks;
using PbiOps.Simulator;

namespace PbiOps.Tests.Hosting;

[Collection(PostgresCollection.Name)]
public sealed class WebhookTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string Address = "https://portal.example.test/hooks/pbi-ops";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The product on the receiving end: it keeps what it was sent and answers as told.</summary>
    private sealed class Receiver : HttpMessageHandler
    {
        public ConcurrentQueue<(Uri Url, Dictionary<string, string> Headers, string Body)> Received { get; } = new();

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received.Enqueue((request.RequestUri!, request.Headers.ToDictionary(x => x.Key, x => string.Join(",", x.Value)), await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Answer);
        }

        public async Task<List<JsonNode>> Events(Func<List<JsonNode>, bool> until)
        {
            for (var attempt = 0; attempt < 300; attempt++)
            {
                var events = Received.Select(x => JsonNode.Parse(x.Body)!).ToList();
                if (until(events)) return events;
                await Task.Delay(100, Cancel);
            }

            throw new TimeoutException($"The events did not arrive. Got: {string.Join(", ", Received.Select(x => (string?)JsonNode.Parse(x.Body)!["event"]))}");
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
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run is { Status: not SyncStatus.Running }) break;
            await Task.Delay(100, Cancel);
        }

        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task<CreatedWebhookResponse> Add(HttpClient owner, string url = Address, string[]? events = null)
    {
        var response = await owner.PostAsJsonAsync("/api/webhooks", new { url, events }, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<CreatedWebhookResponse>(Json, Cancel))!;
    }

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    [Fact]
    public async Task A_test_delivery_arrives_signed_so_the_receiver_can_tell_it_is_genuine_and_fresh()
    {
        var receiver = new Receiver();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = receiver };
        using var owner = await Owner(factory);

        var created = await Add(owner, events: [WebhookEvents.PlanFinished]);
        (await owner.PostAsync($"/api/webhooks/{created.Webhook.Id}/test", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await receiver.Events(x => x.Count == 1);

        created.Secret.ShouldStartWith("whsec_");
        created.Webhook.Url.ShouldBe(Address);
        created.Webhook.Events.ShouldBe([WebhookEvents.PlanFinished]);
        var (url, headers, body) = receiver.Received.Single();
        url.ShouldBe(new Uri(Address));
        (headers["X-PbiOps-Event"], headers["User-Agent"].StartsWith("PBI-Ops/")).ShouldBe(("ping", true));

        // The receiver checks the signature over the time and the exact body, with the secret it was given.
        var timestamp = long.Parse(headers["X-PbiOps-Timestamp"]);
        headers["X-PbiOps-Signature"].ShouldBe(Webhook.Sign(created.Secret, timestamp, body));
        Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp).ShouldBeLessThan(60);
        headers["X-PbiOps-Signature"].ShouldNotBe(Webhook.Sign(created.Secret, timestamp, body + " "));
        headers["X-PbiOps-Signature"].ShouldNotBe(Webhook.Sign(created.Secret, timestamp + 300, body));

        var envelope = JsonNode.Parse(body)!;
        ((string)envelope["event"]!, (string)envelope["id"]!, (string)envelope["data"]!["askedBy"]!).ShouldBe(("ping", headers["X-PbiOps-Delivery"], "owner@example.com"));

        // The secret is shown once and stored encrypted; the list never carries it.
        (await owner.GetStringAsync("/api/webhooks", Cancel)).ShouldNotContain(created.Secret);
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<FleetDbContext>().Webhooks.AsNoTracking().SingleAsync(Cancel)).ProtectedSecret.ShouldNotContain(created.Secret);

        var delivery = (await Get<List<WebhookDeliveryResponse>>(owner, $"/api/webhooks/{created.Webhook.Id}/deliveries")).ShouldHaveSingleItem();
        (delivery.Event, delivery.State, delivery.Attempts, delivery.Status).ShouldBe(("ping", "delivered", 1, 200));
        var listed = (await Get<WebhookListResponse>(owner, "/api/webhooks")).Webhooks.ShouldHaveSingleItem();
        (listed.Waiting, listed.GivenUp, listed.LastError, listed.LastDeliveredAt.HasValue).ShouldBe((0, 0, null, true));
    }

    [Fact]
    public async Task A_delivery_that_fails_is_kept_and_tried_again_later_and_a_redirect_is_not_followed()
    {
        var receiver = new Receiver { Answer = HttpStatusCode.ServiceUnavailable };
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = receiver };
        using var owner = await Owner(factory);
        var first = await Add(owner);
        await owner.PostAsync($"/api/webhooks/{first.Webhook.Id}/test", null, Cancel);
        await receiver.Events(x => x.Count == 1);

        WebhookDeliveryResponse failed = null!;
        for (var attempt = 0; attempt < 100 && failed is not { Attempts: 1 }; attempt++)
        {
            await Task.Delay(50, Cancel);
            failed = (await Get<List<WebhookDeliveryResponse>>(owner, $"/api/webhooks/{first.Webhook.Id}/deliveries")).Single();
        }

        (failed.State, failed.Attempts, failed.Status, failed.Error).ShouldBe(("waiting", 1, 503, "It answered 503."));
        (failed.NextAttemptAt!.Value - DateTimeOffset.UtcNow).TotalSeconds.ShouldBeInRange(40, 61);
        (await Get<WebhookListResponse>(owner, "/api/webhooks")).Webhooks.Single().LastError.ShouldBe("It answered 503.");
        // It waits its minute: nothing more arrives meanwhile.
        await Task.Delay(400, Cancel);
        receiver.Received.Count.ShouldBe(1);

        receiver.Answer = HttpStatusCode.Redirect;
        var second = await Add(owner, "https://moved.example.test/hook");
        await owner.PostAsync($"/api/webhooks/{second.Webhook.Id}/test", null, Cancel);
        await receiver.Events(x => x.Count == 2);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            failed = (await Get<List<WebhookDeliveryResponse>>(owner, $"/api/webhooks/{second.Webhook.Id}/deliveries")).Single();
            if (failed.Attempts == 1) break;
            await Task.Delay(50, Cancel);
        }

        failed.Error.ShouldBe("It answered with a redirect, which is not followed.");

        (await owner.DeleteAsync($"/api/webhooks/{first.Webhook.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Get<WebhookListResponse>(owner, "/api/webhooks")).Webhooks.Select(x => x.Id).ShouldBe([second.Webhook.Id]);
    }

    [Fact]
    public void A_delivery_is_tried_six_times_over_about_fifteen_hours_and_then_given_up()
    {
        var now = new DateTimeOffset(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
        var delivery = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "ping", "{}", now);
        var waits = new List<TimeSpan>();

        while (delivery.NextAttemptAt is { } due)
        {
            delivery.Failed(500, "It answered 500.", due);
            if (delivery.NextAttemptAt is { } next) waits.Add(next - due);
        }

        waits.ShouldBe([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(12)]);
        (delivery.Attempts, delivery.GivenUp, delivery.DeliveredAt).ShouldBe((6, true, null));
        Webhook.Sign("whsec_test", 1795000000, """{"a":1}""").ShouldBe("sha256=" + Convert.ToHexStringLower(
            System.Security.Cryptography.HMACSHA256.HashData("whsec_test"u8.ToArray(), """1795000000.{"a":1}"""u8.ToArray())));
    }

    [Theory]
    [InlineData("http://portal.example.test/hook", "The address must start with https://.")]
    [InlineData("portal.example.test/hook", "Enter a full address, like https://portal.example.com/hooks/pbi-ops.")]
    [InlineData("", "Enter a full address, like https://portal.example.com/hooks/pbi-ops.")]
    [InlineData("https://user:pw@portal.example.test/hook", "Leave any user name and password out of the address. Deliveries are signed instead.")]
    [InlineData("https://api.powerbi.com/v1.0/myorg/groups", "PBI-Ops does not deliver to Microsoft's own services.")]
    [InlineData("https://169.254.169.254/latest/meta-data", "That address is not one PBI-Ops delivers to.")]
    [InlineData("https://127.0.0.1:8443/hook", "That address is not one PBI-Ops delivers to.")]
    [InlineData("https://[::1]/hook", "That address is not one PBI-Ops delivers to.")]
    public async Task An_address_that_must_not_be_delivered_to_is_refused_when_it_is_entered(string url, string problem)
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = new Receiver() };
        using var owner = await Owner(factory);

        var refused = await owner.PostAsJsonAsync("/api/webhooks", new { url }, Cancel);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["url"].ShouldBe([problem]);
    }

    [Fact]
    public void Private_networks_are_delivered_to_and_the_range_that_holds_a_machines_own_credentials_never_is()
    {
        var strict = new WebhookOptions(AllowHttp: false, AllowLoopback: false, TimeSpan.FromSeconds(5));
        var local = strict with { AllowLoopback = true, AllowHttp = true };
        bool Allowed(string address, WebhookOptions options) => WebhookTargets.IsAllowed(IPAddress.Parse(address), options);

        foreach (var address in new[] { "10.20.30.40", "192.168.1.10", "172.16.5.5", "203.0.113.9", "2001:db8::1", "fd00::1234" }) Allowed(address, strict).ShouldBeTrue(address);
        foreach (var address in new[] { "169.254.169.254", "::ffff:169.254.169.254", "fe80::1", "224.0.0.1", "0.0.0.0", "::", "255.255.255.255", "ff02::1" })
        {
            Allowed(address, local).ShouldBeFalse(address);
        }

        foreach (var address in new[] { "127.0.0.1", "::1", "::ffff:127.0.0.1" })
        {
            (Allowed(address, strict), Allowed(address, local)).ShouldBe((false, true), address);
        }

        WebhookTargets.Validate("http://localhost:5000/hook", local).ShouldBeNull();
        WebhookTargets.Validate("https://portal.example.test/hook", strict).ShouldBeNull();
    }

    [Fact]
    public async Task Webhooks_are_for_owners_to_manage_and_only_known_events_can_be_asked_for()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = new Receiver() };
        using var owner = await Owner(factory);
        await owner.PostAsJsonAsync("/api/operators", new { email = "operator@example.com", role = "Operator", password = "a first long password" }, Cancel);
        using var op = factory.CreateClient();
        await op.PostAsJsonAsync("/api/session", new SignInRequest("operator@example.com", "a first long password"), Cancel);

        (await op.GetAsync("/api/webhooks", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await op.PostAsJsonAsync("/api/webhooks", new { url = Address }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync("/api/webhooks", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await owner.PostAsJsonAsync("/api/webhooks", new { url = Address, events = new[] { "made.up" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Asking for nothing in particular means everything.
        (await Add(owner)).Webhook.Events.Order().ShouldBe(WebhookEvents.All.Order());
        (await Get<WebhookListResponse>(owner, "/api/webhooks")).Events.ShouldBe(WebhookEvents.All);
        (await owner.PostAsync($"/api/webhooks/{Guid.NewGuid()}/test", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task What_happens_in_the_fleet_is_told_to_the_addresses_that_asked()
    {
        var receiver = new Receiver();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = receiver };
        using var owner = await Owner(factory, demoFleet: true);
        await Add(owner);
        // Another address that only wants to hear about plans.
        await Add(owner, "https://ops.example.test/plans", [WebhookEvents.PlanFinished]);

        var created = await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Newco" } }, Cancel);
        var plan = (await created.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        (await owner.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var events = await receiver.Events(x =>
            x.Count(e => (string?)e["event"] == WebhookEvents.PlanFinished) == 2
            && x.Exists(e => (string?)e["event"] == WebhookEvents.FindingOpened && (string?)e["data"]!["customer"] == "newco"));
        static string Kind(JsonNode x) => (string)x["event"]!;
        static bool Any(List<JsonNode> all, string kind) => all.Exists(x => Kind(x) == kind);

        // The plan finishing is told to both; everything else only to the address that asked for everything.
        receiver.Received.Where(x => x.Url.Host == "ops.example.test").Select(x => (string)JsonNode.Parse(x.Body)!["event"]!).ShouldBe([WebhookEvents.PlanFinished]);
        var finished = events.First(x => Kind(x) == WebhookEvents.PlanFinished)["data"]!;
        ((string)finished["title"]!, (string)finished["status"]!, (int)finished["failed"]!, (string)finished["kind"]!).ShouldBe(("Onboard Newco", "Succeeded", 0, "Onboard"));

        // The import that followed found the new customer, and the finding that it has no reports yet. Where an import was
        // still running when the plan finished, a second one follows it; the last one is the one that saw everything.
        var imported = events.Last(x => Kind(x) == WebhookEvents.ImportFinished)["data"]!;
        ((string)imported["status"]!, (int)imported["customers"]!).ShouldBe(("Succeeded", DemoFleet.UatCustomerCount + 1));
        var added = events.Single(x => Kind(x) == WebhookEvents.CustomerAdded)["data"]!;
        ((string)added["name"]!, (string)added["key"]!).ShouldBe(("Newco", "newco"));
        var opened = events.Where(x => Kind(x) == WebhookEvents.FindingOpened).Select(x => x["data"]!).ToList();
        opened.Select(x => ((string)x["rule"]!, (string?)x["customer"], (string)x["severity"]!)).ShouldContain((FindingRules.NoReports, "newco", "Warning"));
        // The findings that were already there before were not announced again.
        opened.Count.ShouldBeLessThan(5);
        Any(events, WebhookEvents.CustomerRemoved).ShouldBeFalse();

        // Taking the customer away again is told too, with its finding resolved.
        var newco = (await Get<List<CustomerSummaryResponse>>(owner, "/api/customers")).Single(x => x.Name == "Newco");
        var offboard = await (await owner.PostAsJsonAsync("/api/plans", new { kind = "Offboard", customerId = newco.Id }, Cancel)).Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel);
        await owner.PostAsync($"/api/plans/{offboard!.Plan.Id}/apply", null, Cancel);
        events = await receiver.Events(x => x.Any(e => Kind(e) == WebhookEvents.CustomerRemoved) && x.Any(e => Kind(e) == WebhookEvents.FindingResolved));
        ((string)events.Single(x => Kind(x) == WebhookEvents.CustomerRemoved)["data"]!["key"]!).ShouldBe("newco");
        events.Where(x => Kind(x) == WebhookEvents.FindingResolved).Select(x => (string)x["data"]!["rule"]!).ShouldContain(FindingRules.NoReports);
        events.Select(x => (string)x["id"]!).ShouldBeUnique();
    }

    /* -------------------------- Expected customers -------------------------- */

    [Fact]
    public async Task The_list_of_expected_customers_is_compared_with_the_fleet_and_the_differences_become_findings()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = new Receiver() };
        using var owner = await Owner(factory, demoFleet: true);
        var customers = await Get<List<CustomerSummaryResponse>>(owner, "/api/customers");
        var before = await Get<FindingsResponse>(owner, "/api/findings");

        // Everyone there is but one, in another spelling, plus one that Power BI does not have.
        var list = customers.Skip(1).Select(x => new { name = x.Name.ToUpperInvariant(), externalId = (string?)null })
            .Append(new { name = "  Promised Co ", externalId = (string?)"crm-42" }).ToList();
        var set = await owner.PutAsJsonAsync("/api/expected-customers", new { customers = list }, Cancel);

        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        var expected = (await set.Content.ReadFromJsonAsync<ExpectedCustomersResponse>(Json, Cancel))!;
        (expected.Missing, expected.NotExpected, expected.Customers.Count, expected.UpdatedAt.HasValue).ShouldBe((1, 1, customers.Count, true));
        expected.Customers.Single(x => !x.Found).ShouldSatisfyAllConditions(
            x => (x.Name, x.ExternalId, x.Found).ShouldBe(("Promised Co", "crm-42", false)), x => x.Packs.ShouldBeEmpty());

        var after = await Get<FindingsResponse>(owner, "/api/findings");
        var missing = after.Findings.Single(x => x.Rule == FindingRules.ExpectedMissing);
        (missing.SubjectName, missing.SubjectType, missing.Severity, missing.Customer).ShouldBe(("Promised Co", "expected-customer", FindingSeverity.Warning, null));
        var extra = after.Findings.Single(x => x.Rule == FindingRules.NotExpected);
        (extra.Customer!.Id, extra.Severity).ShouldBe((customers[0].Id, FindingSeverity.Info));
        // Being off the list is worth knowing and does not change the customer's health.
        (await Get<List<CustomerSummaryResponse>>(owner, "/api/customers")).Single(x => x.Id == customers[0].Id).Status.ShouldBe(customers[0].Status);

        // An empty list turns the comparison off again.
        (await owner.PutAsJsonAsync("/api/expected-customers", new { customers = Array.Empty<object>() }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get<FindingsResponse>(owner, "/api/findings")).Findings.Count.ShouldBe(before.Findings.Count);
        var cleared = await Get<ExpectedCustomersResponse>(owner, "/api/expected-customers");
        (cleared.Missing, cleared.NotExpected, cleared.UpdatedAt, cleared.Customers.Count).ShouldBe((0, 0, null, 0));
    }

    [Fact]
    public async Task The_host_product_keeps_the_list_up_to_date_itself_with_a_key_that_may_manage()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { WebhookNetwork = new Receiver() };
        using var owner = await Owner(factory, demoFleet: true);

        async Task<HttpClient> Key(string scope)
        {
            var created = await (await owner.PostAsJsonAsync("/api/keys", new { name = scope, scope }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel);
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created!.Secret);
            return client;
        }

        using var reader = await Key("Read");
        using var manager = await Key("Manage");
        var body = new { customers = new[] { new { name = "Promised Co" } } };

        (await reader.PutAsJsonAsync("/api/v1/expected-customers", body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.PutAsJsonAsync("/api/v1/expected-customers", body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var seen = await Get<ExpectedCustomersResponse>(reader, "/api/v1/expected-customers");
        (seen.Missing, seen.NotExpected).ShouldBe((1, DemoFleet.UatCustomerCount));

        // What cannot be a list is refused whole; the list there was stays.
        foreach (var bad in new object[]
        {
            new { customers = new[] { new { name = " " } } },
            new { customers = new[] { new { name = new string('x', 101) } } },
        })
        {
            (await manager.PutAsJsonAsync("/api/v1/expected-customers", bad, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await Get<ExpectedCustomersResponse>(owner, "/api/expected-customers")).Customers.ShouldHaveSingleItem().Name.ShouldBe("Promised Co");
        (await factory.CreateClient().GetAsync("/api/expected-customers", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
