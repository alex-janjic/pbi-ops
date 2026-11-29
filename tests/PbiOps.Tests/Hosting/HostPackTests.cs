using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Hosting;

/// <summary>
/// The product that sells the reports knows which customer bought which pack. It says so through the host
/// API, by name, also for a customer that is not in Power BI yet, and PBI-Ops holds each customer to it.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class HostPackTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    /// <summary>The owner, signed in, with the demo UAT fleet imported and customers confirmed.</summary>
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

    private static async Task<HttpClient> Key(FleetServerFactory factory, HttpClient owner, string scope)
    {
        var created = await (await owner.PostAsJsonAsync("/api/keys", new { name = scope, scope }, Cancel)).Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created!.Secret);
        return client;
    }

    /// <summary>Two packs: Premium holds the demo fleet's four add-on reports and nobody has it yet; Trial holds one of them.</summary>
    private static async Task MakePacks(HttpClient owner)
    {
        object[] Items(IEnumerable<string> names) => [.. names.Select(name => new { name, kind = "PaginatedReport" })];
        (await owner.PostAsJsonAsync("/api/packs", new { name = "Premium", items = Items(DemoFleet.AddOnReports) }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await owner.PostAsJsonAsync("/api/packs", new { name = "Trial", items = Items(DemoFleet.AddOnReports.Take(1)) }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    private static async Task<string[]> Refused(HttpResponseMessage response, string field)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors[field];
    }

    [Fact]
    public async Task The_host_reads_the_packs_and_says_which_a_customer_has_by_name()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await MakePacks(owner);
        using var reader = await Key(factory, owner, "Read");
        using var manager = await Key(factory, owner, "Manage");
        var customer = (await Get<List<HostCustomerResponse>>(reader, "/api/v1/customers"))[0];
        customer.Packs.ShouldBeEmpty();

        var packs = await Get<List<HostPackResponse>>(reader, "/api/v1/packs");
        packs.Select(x => (x.Name, x.Items.Count, x.Customers)).ShouldBe([("Premium", 4, 0), ("Trial", 1, 0)]);
        packs[0].Items.Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        packs[0].Items.ShouldAllBe(x => x.Kind == CatalogKind.PaginatedReport);

        // A key that only reads cannot say what a customer has.
        (await reader.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = new[] { "Premium" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // The pack is named in any spelling, and the customer by its name or its ID.
        var set = await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Name.ToUpperInvariant()}/packs", new { packs = new[] { " premium ", "TRIAL", "Premium" } }, Cancel);
        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        var said = (await set.Content.ReadFromJsonAsync<HostCustomerPacksResponse>(Json, Cancel))!;
        (said.Customer, said.Exists).ShouldBe((customer.Key, true));
        said.Packs.ShouldBe(["Premium", "Trial"]);

        (await Get<HostCustomerPacksResponse>(reader, $"/api/v1/customers/{customer.Id}/packs")).Packs.ShouldBe(["Premium", "Trial"]);
        (await Get<HostCustomerDetailResponse>(reader, $"/api/v1/customers/{customer.Key}")).Customer.Packs.ShouldBe(["Premium", "Trial"]);
        (await Get<List<HostCustomerResponse>>(reader, "/api/v1/customers")).Where(x => x.Packs!.Count > 0).Select(x => x.Key).ShouldBe([customer.Key]);
        (await Get<List<HostPackResponse>>(reader, "/api/v1/packs")).Select(x => x.Customers).ShouldBe([1, 1]);

        // What the host said is what the screens show: the customer is expected to have the pack's reports.
        var page = await Get<CustomerDetailResponse>(owner, $"/api/customers/{customer.Id}");
        page.Packs!.Where(x => x.Given).Select(x => x.Name).ShouldBe(["Premium", "Trial"]);

        // The list replaces what there was; an empty one takes everything away.
        (await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = new[] { "Trial" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get<HostCustomerPacksResponse>(reader, $"/api/v1/customers/{customer.Key}/packs")).Packs.ShouldBe(["Trial"]);
        (await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = Array.Empty<string>() }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get<HostCustomerPacksResponse>(reader, $"/api/v1/customers/{customer.Key}/packs")).Packs.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_name_that_is_no_pack_refuses_the_request_and_changes_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await MakePacks(owner);
        using var manager = await Key(factory, owner, "Manage");
        var customer = (await Get<List<HostCustomerResponse>>(manager, "/api/v1/customers"))[0];
        (await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = new[] { "Trial" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Refused(await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = new[] { "Premium", "Platinum" } }, Cancel), "packs"))
            .ShouldBe(["There is no pack called Platinum. Nothing was changed."]);
        (await Refused(await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { packs = new[] { "Gold", "", "Platinum" } }, Cancel), "packs"))
            .ShouldBe(["There are no packs called Gold, (no name), Platinum. Nothing was changed."]);
        (await Refused(await manager.PutAsJsonAsync($"/api/v1/customers/{customer.Key}/packs", new { }, Cancel), "packs"))
            .ShouldBe(["List the packs the customer has. An empty list takes every pack away."]);
        (await Get<HostCustomerPacksResponse>(manager, $"/api/v1/customers/{customer.Key}/packs")).Packs.ShouldBe(["Trial"]);

        // An ID that is no customer's means nobody, and so does something that cannot be a name.
        (await manager.PutAsJsonAsync($"/api/v1/customers/{Guid.NewGuid()}/packs", new { packs = new[] { "Trial" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await manager.GetAsync($"/api/v1/customers/{new string('x', 101)}/packs", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await factory.CreateClient().GetAsync("/api/v1/packs", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_customer_that_is_not_in_power_bi_yet_can_be_given_a_pack_and_its_onboarding_follows_it()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await MakePacks(owner);
        using var manager = await Key(factory, owner, "Manage");
        var report = DemoFleet.AddOnReports[0];
        var body = new ByteArrayContent(Rdl);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        (await owner.PostAsync($"/api/releases?fileName={Uri.EscapeDataString(report + ".rdl")}", body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // The product sold Premium to a customer nobody has set up yet.
        var set = await manager.PutAsJsonAsync("/api/v1/customers/Newco/packs", new { packs = new[] { "Premium" } }, Cancel);
        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await set.Content.ReadFromJsonAsync<HostCustomerPacksResponse>(Json, Cancel))!.ShouldSatisfyAllConditions(
            x => x.Customer.ShouldBe("newco"), x => x.Exists.ShouldBeFalse(), x => x.Packs.ShouldBe(["Premium"]));
        (await Get<List<HostPackResponse>>(manager, "/api/v1/packs")).Single(x => x.Name == "Premium").Customers.ShouldBe(1);
        (await manager.GetAsync("/api/v1/customers/Newco", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "it is still not a customer");

        // Onboarding it asks for no pack, and the plan carries the pack's report all the same and says why.
        var written = await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Newco" } }, Cancel);
        written.StatusCode.ShouldBe(HttpStatusCode.Created, await written.Content.ReadAsStringAsync(Cancel));
        var plan = (await written.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        plan.Notes.ShouldContain("Newco was already given the pack Premium, so its reports are part of this plan.");
        plan.Notes.ShouldNotContain(x => x.StartsWith("When this plan is applied"));
        plan.Steps.ShouldContain(x => x.Summary.Contains(report));

        // Another customer's onboarding is untouched by it.
        var other = await owner.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Otherco" } }, Cancel);
        (await other.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!.Steps.ShouldNotContain(x => x.Summary.Contains(report));

        (await owner.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            plan = await Get<PlanResponse>(owner, $"/api/plans/{plan.Plan.Id}");
            if (plan.Plan.Status != PlanStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        plan.Plan.Status.ShouldBe(PlanStatus.Succeeded, plan.Plan.Detail);

        // Once the next import has found it, it is a customer that has the pack, as the host said all along.
        HostCustomerPacksResponse? packs = null;
        for (var attempt = 0; attempt < 600 && packs is not { Exists: true }; attempt++)
        {
            await Task.Delay(100, Cancel);
            packs = await Get<HostCustomerPacksResponse>(manager, "/api/v1/customers/newco/packs");
        }

        packs.ShouldNotBeNull().ShouldSatisfyAllConditions(x => x.Exists.ShouldBeTrue(), x => x.Packs.ShouldBe(["Premium"]));
        var detail = await Get<HostCustomerDetailResponse>(manager, "/api/v1/customers/newco");
        detail.Customer.Packs.ShouldBe(["Premium"]);
        detail.Reports.ShouldContain(x => x.Name == report);
    }

    [Fact]
    public async Task The_list_of_expected_customers_can_say_each_customers_packs_and_leaves_alone_what_it_does_not_mention()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await MakePacks(owner);
        using var reader = await Key(factory, owner, "Read");
        using var manager = await Key(factory, owner, "Manage");
        var customers = await Get<List<HostCustomerResponse>>(reader, "/api/v1/customers");
        var (first, second, third) = (customers[0], customers[1], customers[2]);
        (await manager.PutAsJsonAsync($"/api/v1/customers/{second.Key}/packs", new { packs = new[] { "Trial" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.PutAsJsonAsync($"/api/v1/customers/{third.Key}/packs", new { packs = new[] { "Trial" } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // One customer with packs, one listed without, one whose packs are taken away, and one that is not in Power BI yet.
        var list = new object[]
        {
            new { name = first.Name, packs = new[] { "premium", "Trial" } },
            new { name = second.Name.ToUpperInvariant() },
            new { name = third.Name, packs = Array.Empty<string>() },
            new { name = "Promised Co", externalId = "crm-42", packs = new[] { "Premium" } },
        };
        (await reader.PutAsJsonAsync("/api/v1/expected-customers", new { customers = list }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var set = await manager.PutAsJsonAsync("/api/v1/expected-customers", new { customers = list }, Cancel);

        set.StatusCode.ShouldBe(HttpStatusCode.OK);
        var expected = (await set.Content.ReadFromJsonAsync<ExpectedCustomersResponse>(Json, Cancel))!;
        expected.Customers.ToDictionary(x => x.Name.ToLowerInvariant(), x => string.Join(",", x.Packs!)).ShouldBe(new Dictionary<string, string>
        {
            [first.Key] = "Premium,Trial",
            [second.Key] = "Trial",
            [third.Key] = "",
            ["promised co"] = "Premium",
        }, ignoreOrder: true);
        (await Get<HostCustomerPacksResponse>(reader, "/api/v1/customers/Promised Co/packs")).ShouldSatisfyAllConditions(
            x => x.Exists.ShouldBeFalse(), x => x.Packs.ShouldBe(["Premium"]));

        // A name that is no pack refuses the whole list: neither the list nor anyone's packs change.
        var bad = new object[] { new { name = first.Name, packs = Array.Empty<string>() }, new { name = "Another Co", packs = new[] { "Platinum" } } };
        (await Refused(await manager.PutAsJsonAsync("/api/v1/expected-customers", new { customers = bad }, Cancel), "packs"))
            .ShouldBe(["There is no pack called Platinum. Nothing was changed."]);
        var after = await Get<ExpectedCustomersResponse>(reader, "/api/v1/expected-customers");
        after.Customers.Count.ShouldBe(4);
        after.Customers.Single(x => x.Name == first.Name).Packs.ShouldBe(["Premium", "Trial"]);

        // A customer that is no longer listed keeps its packs: the list says who should exist, not who lost what.
        (await manager.PutAsJsonAsync("/api/v1/expected-customers", new { customers = new[] { new { name = second.Name } } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get<HostCustomerPacksResponse>(reader, $"/api/v1/customers/{first.Key}/packs")).Packs.ShouldBe(["Premium", "Trial"]);
        (await Get<HostCustomerPacksResponse>(reader, $"/api/v1/customers/{second.Key}/packs")).Packs.ShouldBe(["Trial"]);

        // The same list, with packs, from the admin's own session.
        (await owner.PutAsJsonAsync("/api/expected-customers", new { customers = new[] { new { name = second.Name, packs = new[] { "Premium" } } } }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Get<ExpectedCustomersResponse>(owner, "/api/expected-customers")).Customers.ShouldHaveSingleItem().Packs.ShouldBe(["Premium"]);
    }
}
