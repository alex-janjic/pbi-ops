using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Catalog;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Catalog;

[Collection(PostgresCollection.Name)]
public sealed class CatalogApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> FleetClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel);
        return client;
    }

    private static async Task<CatalogResponse> Catalog(HttpClient client) =>
        (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;

    private static Task<HttpResponseMessage> Decide(HttpClient client, string name, CatalogKind kind, bool? isStandard) =>
        client.PutAsJsonAsync("/api/catalog/decision", new { name, kind = kind.ToString(), isStandard }, Cancel);

    [Theory]
    [InlineData("GET", "/api/catalog")]
    [InlineData("GET", "/api/catalog/item?name=x&kind=PaginatedReport")]
    [InlineData("PUT", "/api/catalog/decision")]
    public async Task The_catalog_needs_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "PUT") request.Content = JsonContent.Create(new { name = "x", kind = "PaginatedReport", isStandard = true });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_catalog_is_worked_out_from_what_customers_have()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);

        var catalog = await Catalog(client);

        catalog.Customers.ShouldBe(DemoFleet.UatCustomerCount);
        catalog.PopulatedCustomers.ShouldBeLessThanOrEqualTo(catalog.Customers);
        catalog.Items.ShouldNotBeEmpty();
        catalog.Items.Select(x => (x.Name, x.Kind)).ShouldBeUnique();
        catalog.StandardItems.ShouldBe(catalog.Items.Count(x => x.IsStandard));
        catalog.Items.ShouldAllBe(x => x.Customers + x.Missing == catalog.PopulatedCustomers);
        catalog.Items.ShouldAllBe(x => !x.Decided);
        catalog.Items.Where(x => x.Coverage >= CatalogInference.StandardShare).ShouldAllBe(x => x.IsStandard);
        catalog.Items.Where(x => x.Kind == CatalogKind.SemanticModel).ShouldAllBe(x => x.CommonDay == null && x.DistinctDays == 0);
        catalog.Items.Where(x => x.Kind != CatalogKind.SemanticModel).ShouldAllBe(x => x.CommonDay != null);
    }

    [Fact]
    public async Task An_item_page_names_the_customers_that_lack_it_and_how_its_copies_are_spread()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var catalog = await Catalog(client);
        var item = catalog.Items.First(x => x.IsStandard && x.Kind == CatalogKind.PaginatedReport && x.Missing > 0);

        var detail = await client.GetFromJsonAsync<CatalogItemDetailResponse>(
            $"/api/catalog/item?name={Uri.EscapeDataString(item.Name)}&kind={item.Kind}", Json, Cancel);

        detail!.Item.ShouldBeEquivalentTo(item);
        // Customers with nothing at all lack it too, so the list can be longer than the count against populated customers.
        detail.MissingFrom.Count.ShouldBe(item.Missing + (catalog.Customers - catalog.PopulatedCustomers));
        detail.MissingFrom.Select(x => x.Name).ShouldBe(detail.MissingFrom.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase));
        detail.Days.Sum(x => x.Customers).ShouldBe(item.Customers);
        detail.Days[0].ShouldBe(new CatalogDayResponse(item.CommonDay!.Value, item.CommonDayCustomers));

        (await client.GetAsync("/api/catalog/item?name=no-such-item&kind=PaginatedReport", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync("/api/catalog/item?name=x&kind=Nonsense", Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_decision_overrides_coverage_and_can_be_taken_back()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var before = await Catalog(client);
        var everywhere = before.Items.First(x => x.Coverage == 1.0);

        (await Decide(client, everywhere.Name, everywhere.Kind, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var ruled = (await Catalog(client)).Items.Single(x => x.Name == everywhere.Name && x.Kind == everywhere.Kind);
        (ruled.IsStandard, ruled.Decided).ShouldBe((false, true));
        (await Catalog(client)).StandardItems.ShouldBe(before.StandardItems - 1);

        (await Decide(client, everywhere.Name, everywhere.Kind, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Catalog(client)).Items.Single(x => x.Name == everywhere.Name && x.Kind == everywhere.Kind).IsStandard.ShouldBeTrue();

        (await Decide(client, everywhere.Name, everywhere.Kind, null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Catalog(client)).Items.Single(x => x.Name == everywhere.Name && x.Kind == everywhere.Kind).Decided.ShouldBeFalse();
        (await Decide(client, "", everywhere.Kind, true)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_customer_page_lists_its_missing_standard_items_and_its_health_says_so()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var catalog = await Catalog(client);
        var item = catalog.Items.First(x => x.IsStandard && x.Missing > 0);
        var lacking = (await client.GetFromJsonAsync<CatalogItemDetailResponse>(
            $"/api/catalog/item?name={Uri.EscapeDataString(item.Name)}&kind={item.Kind}", Json, Cancel))!.MissingFrom;
        var customers = await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel);
        var customer = customers!.First(x => lacking.Any(l => l.Id == x.Id) && x.Reports > 0);

        var detail = await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{customer.Id}", Json, Cancel);

        detail!.MissingStandard.ShouldContain(new MissingItemResponse(item.Name, item.Kind));
        detail.Customer.Reasons.Select(x => x.Code).ShouldContain(FindingRules.MissingStandard);
        detail.Customer.Status.ShouldNotBe(HealthStatus.Healthy);

        // Ruling the item out of the standard set takes it off the customer's list.
        foreach (var missing in detail.MissingStandard) await Decide(client, missing.Name, missing.Kind, false);
        var after = await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{customer.Id}", Json, Cancel);
        after!.MissingStandard.ShouldBeEmpty();
        after.Customer.Reasons.Select(x => x.Code).ShouldNotContain(FindingRules.MissingStandard);
    }

    [Fact]
    public async Task Before_customers_are_confirmed_the_catalog_is_empty()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);

        var catalog = await Catalog(client);

        (catalog.Customers, catalog.PopulatedCustomers, catalog.Items.Count).ShouldBe((0, 0, 0));
    }
}
