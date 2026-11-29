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
using PbiOps.Core.Findings;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Catalog;

/// <summary>
/// Packs through the API, on the demo fleet: one customer in five has the same four add-on reports, and two of
/// those lack a report. PBI-Ops must find that, let it be named, and from then on hold each customer to it.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PackApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");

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

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
    private static async Task<HttpClient> FleetClient(FleetServerFactory factory)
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

    private static async Task<PacksResponse> Packs(HttpClient client) => (await client.GetFromJsonAsync<PacksResponse>("/api/packs", Json, Cancel))!;

    private static async Task<PackDetailResponse> Pack(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<PackDetailResponse>($"/api/packs/{id}", Json, Cancel))!;

    private static async Task<CustomerDetailResponse> Customer(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<CustomerDetailResponse>($"/api/customers/{id}", Json, Cancel))!;

    private static object[] Keys(IEnumerable<PackItemResponse> items) => [.. items.Select(x => new { name = x.Name, kind = x.Kind.ToString() })];

    /// <summary>Names the pack the demo fleet holds without knowing it, and gives it to the customers that have it.</summary>
    private static async Task<Guid> MakePremium(HttpClient client)
    {
        var suggestion = (await Packs(client)).Suggestions[0];
        var response = await client.PostAsJsonAsync(
            "/api/packs", new { name = "Premium", items = Keys(suggestion.Items), customerIds = suggestion.Customers.Select(x => x.Id) }, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PackResponse>(Json, Cancel))!.Id;
    }

    private static async Task<IReadOnlyDictionary<string, string[]>> Refused(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors.ToDictionary(x => x.Key, x => x.Value);
    }

    [Theory]
    [InlineData("GET", "/api/packs")]
    [InlineData("POST", "/api/packs")]
    [InlineData("GET", "/api/packs/0198a000-0000-7000-8000-000000000000")]
    [InlineData("PUT", "/api/packs/0198a000-0000-7000-8000-000000000000")]
    [InlineData("DELETE", "/api/packs/0198a000-0000-7000-8000-000000000000")]
    [InlineData("PUT", "/api/packs/0198a000-0000-7000-8000-000000000000/customers/0198a000-0000-7000-8000-000000000001")]
    [InlineData("DELETE", "/api/packs/0198a000-0000-7000-8000-000000000000/customers/0198a000-0000-7000-8000-000000000001")]
    public async Task Packs_need_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT" && !path.Contains("/customers/")) request.Content = JsonContent.Create(new { name = "x" });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task What_the_same_customers_already_have_is_offered_as_a_pack_and_becomes_one_when_named()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);

        var before = await Packs(client);
        before.Packs.ShouldBeEmpty();
        var suggestion = before.Suggestions[0];
        suggestion.Items.Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        // One customer in five among the sixty, and the two that lack a report are still counted in.
        suggestion.Customers.Count.ShouldBe(12);
        suggestion.Items.Select(x => x.Customers).Order().ShouldBe([10, 12, 12, 12]);

        var id = await MakePremium(client);

        var after = await Packs(client);
        after.Packs.ShouldHaveSingleItem().ShouldBe(new PackResponse(id, "Premium", 4, 12, WithGaps: 2, NotGiven: 0));
        after.Suggestions.ShouldNotContain(x => x.Items.Any(i => DemoFleet.AddOnReports.Contains(i.Name)));

        // The catalog says which pack each report is in, and counts as missing only where it is expected.
        var catalog = (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;
        var packed = catalog.Items.Where(x => x.Packs!.Count > 0).ToList();
        packed.Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        packed.ShouldAllBe(x => !x.IsStandard && x.Packs!.SequenceEqual(new[] { "Premium" }));
        packed.Sum(x => x.Missing).ShouldBe(2);

        var lacking = packed.Single(x => x.Missing == 2);
        var item = (await client.GetFromJsonAsync<CatalogItemDetailResponse>(
            $"/api/catalog/item?name={Uri.EscapeDataString(lacking.Name)}&kind={lacking.Kind}", Json, Cancel))!;
        item.MissingFrom.Count.ShouldBe(2, "only customers given the pack can lack what is in it");
        var short_ = item.MissingFrom[0];

        // That customer is told what it lacks and why it is expected to have it.
        var page = await Customer(client, short_.Id);
        page.MissingStandard.ShouldContain(new MissingItemResponse(lacking.Name, lacking.Kind, "Premium"));
        page.Packs.ShouldHaveSingleItem().ShouldBe(new CustomerPackResponse(id, "Premium", Given: true, Items: 4, Has: 3));
        var findings = (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!;
        findings.Findings.Single(x => x.Rule == FindingRules.MissingStandard && x.Customer?.Id == short_.Id).ShouldSatisfyAllConditions(
            x => x.Title.ShouldBe("Expected items missing"), x => x.Text.ShouldContain("it should have"));
        findings.Findings.ShouldNotContain(x => x.Rule == FindingRules.PackNotGiven);

        var detail = await Pack(client, id);
        (detail.Name, detail.Items.Count, detail.Customers.Count, detail.Customers.Count(x => x.Given)).ShouldBe(("Premium", 4, 60, 12));
        detail.Customers.Where(x => x.Given).Select(x => x.Has).Order().First().ShouldBe(3);
        detail.Customers.Where(x => !x.Given).ShouldAllBe(x => x.Has == 0);
        detail.Candidates.ShouldNotContain(x => DemoFleet.AddOnReports.Contains(x.Name));
        detail.Candidates.Count.ShouldBe(catalog.Items.Count - 4);
    }

    [Fact]
    public async Task Giving_a_pack_makes_a_customer_expected_to_have_it_and_taking_it_back_shows_what_it_has_without_it()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var id = await MakePremium(client);
        var pack = await Pack(client, id);
        var without = pack.Customers.First(x => !x.Given);
        var with = pack.Customers.First(x => x is { Given: true, Has: 4 });

        (await client.PutAsync($"/api/packs/{id}/customers/{without.Id}", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // Saying it twice changes nothing.
        (await client.PutAsync($"/api/packs/{id}/customers/{without.Id}", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var given = await Customer(client, without.Id);
        given.Packs!.Single().Given.ShouldBeTrue();
        given.MissingStandard.Where(x => x.Pack == "Premium").Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        (await Packs(client)).Packs.Single().ShouldSatisfyAllConditions(x => x.Customers.ShouldBe(13), x => x.WithGaps.ShouldBe(3));

        (await client.DeleteAsync($"/api/packs/{id}/customers/{without.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Customer(client, without.Id)).MissingStandard.ShouldNotContain(x => x.Pack != null);

        // Taken from a customer that has the reports: they stay, and are named as not belonging to a pack it has.
        (await client.DeleteAsync($"/api/packs/{id}/customers/{with.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var taken = await Customer(client, with.Id);
        taken.Packs!.Single().ShouldBe(new CustomerPackResponse(id, "Premium", Given: false, Items: 4, Has: 4));
        taken.Ungiven!.Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        taken.Ungiven!.ShouldAllBe(x => x.Packs.SequenceEqual(new[] { "Premium" }));
        (await Packs(client)).Packs.Single().NotGiven.ShouldBe(1);

        var finding = (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!.Findings
            .Single(x => x.Rule == FindingRules.PackNotGiven);
        (finding.Customer!.Id, finding.Severity, finding.Title).ShouldBe((with.Id, FindingSeverity.Info, "Items from a pack it was not given"));
        finding.Text.ShouldStartWith("It has 4 items from packs it was not given: ");

        (await client.PutAsync($"/api/packs/{Guid.NewGuid()}/customers/{with.Id}", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PutAsync($"/api/packs/{id}/customers/{Guid.NewGuid()}", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"/api/packs/{id}/customers/{Guid.NewGuid()}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_pack_is_named_once_holds_only_what_the_catalog_knows_and_can_be_changed_and_removed()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var id = await MakePremium(client);
        var pack = await Pack(client, id);

        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = "  " }, Cancel)))["name"].ShouldBe(["Give the pack a name."]);
        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = "premium" }, Cancel)))["name"].ShouldBe(["A pack of that name exists already."]);
        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = new string('x', 101) }, Cancel)))["name"].ShouldBe(["Use at most 100 characters."]);
        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = "Trial", items = new[] { new { name = "No such report", kind = "PaginatedReport" } } }, Cancel)))
            ["items"].ShouldBe(["Not in the catalog: No such report."]);
        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = "Trial", items = new[] { new { name = "x" } } }, Cancel)))
            ["items"].ShouldBe(["Say each item by its name and kind."]);
        (await Refused(await client.PostAsJsonAsync("/api/packs", new { name = "Trial", customerIds = new[] { Guid.NewGuid() } }, Cancel)))
            ["customerIds"].ShouldBe(["Choose only customers that exist."]);
        (await Packs(client)).Packs.Count.ShouldBe(1, "a refused pack is not made");

        // A name alone renames; what is left out stays as it is.
        (await client.PutAsJsonAsync($"/api/packs/{id}", new { name = "Premium reporting" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var renamed = await Pack(client, id);
        (renamed.Name, renamed.Items.Count, renamed.Customers.Count(x => x.Given)).ShouldBe(("Premium reporting", 4, 12));

        // Items alone change what is in it; customers alone change who has it.
        (await client.PutAsJsonAsync($"/api/packs/{id}", new { items = Keys(pack.Items.Take(2)) }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync($"/api/packs/{id}", new { customerIds = pack.Customers.Take(3).Select(x => x.Id) }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var changed = await Pack(client, id);
        (changed.Name, changed.Items.Count, changed.Customers.Count(x => x.Given)).ShouldBe(("Premium reporting", 2, 3));
        changed.Customers.Where(x => x.Given).Select(x => x.Id).ShouldBe(pack.Customers.Take(3).Select(x => x.Id), ignoreOrder: true);
        (await Refused(await client.PutAsJsonAsync($"/api/packs/{id}", new { name = "" }, Cancel)))["name"].ShouldBe(["Give the pack a name."]);
        (await client.PutAsJsonAsync($"/api/packs/{Guid.NewGuid()}", new { name = "x" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Removing the pack removes nothing else: its reports are still in the catalog, in no pack.
        (await client.DeleteAsync($"/api/packs/{id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.DeleteAsync($"/api/packs/{id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync($"/api/packs/{id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var catalog = (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;
        catalog.Items.Where(x => DemoFleet.AddOnReports.Contains(x.Name)).ShouldSatisfyAllConditions(
            x => x.Count().ShouldBe(4), x => x.ShouldAllBe(i => i.Packs!.Count == 0));
        (await Packs(client)).Suggestions.ShouldContain(x => x.Items.Any(i => DemoFleet.AddOnReports.Contains(i.Name)), "it looks like a pack again");
    }

    [Fact]
    public async Task Putting_a_report_most_customers_have_in_a_pack_stops_it_being_standard_until_it_is_ruled_so()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        async Task<CatalogItemResponse> Item(string name) =>
            (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!.Items.Single(x => x.Name == name && x.Kind == CatalogKind.PaginatedReport);
        var common = (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!.Items
            .First(x => x is { IsStandard: true, Decided: false, Kind: CatalogKind.PaginatedReport, Missing: > 0 });

        var made = await client.PostAsJsonAsync("/api/packs", new { name = "Core", items = new[] { new { name = common.Name, kind = "PaginatedReport" } } }, Cancel);
        made.StatusCode.ShouldBe(HttpStatusCode.Created);

        // Nobody was given the pack, so nobody is expected to have the report and nobody lacks it.
        (await Item(common.Name)).ShouldSatisfyAllConditions(x => x.IsStandard.ShouldBeFalse(), x => x.Missing.ShouldBe(0), x => x.Packs!.ShouldBe(["Core"]));

        (await client.PutAsJsonAsync("/api/catalog/decision", new { name = common.Name, kind = "PaginatedReport", isStandard = true }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Item(common.Name)).ShouldSatisfyAllConditions(x => x.IsStandard.ShouldBeTrue(), x => x.Missing.ShouldBe(common.Missing), x => x.Packs!.ShouldBe(["Core"]));
    }

    [Fact]
    public async Task A_customer_onboarded_with_a_pack_gets_its_reports_and_has_the_pack_once_the_plan_is_applied()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await FleetClient(factory);
        var id = await MakePremium(client);
        var report = DemoFleet.AddOnReports[0];

        var body = new ByteArrayContent(Rdl);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        (await client.PostAsync($"/api/releases?fileName={Uri.EscapeDataString(report + ".rdl")}", body, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Created);

        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;
        options.Packs.ShouldHaveSingleItem().ShouldBe(new PlanPackResponse(id, "Premium", Reports: 4, ReleasedReports: 1));

        var written = await client.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Newco", packs = new[] { id } } }, Cancel);
        written.StatusCode.ShouldBe(HttpStatusCode.Created, await written.Content.ReadAsStringAsync(Cancel));
        var plan = (await written.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
        plan.Notes.ShouldContain("When this plan is applied, Newco is recorded as having the pack Premium.");
        plan.Steps.ShouldContain(x => x.Summary.Contains(report));

        // Writing the plan gave nobody anything.
        (await Packs(client)).Packs.Single().Customers.ShouldBe(12);
        (await Refused(await client.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Otherco", packs = new[] { Guid.NewGuid() } } }, Cancel)))
            ["packs"].ShouldBe(["Choose only from the packs that exist."]);

        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{plan.Plan.Id}", Json, Cancel))!;
            if (plan.Plan.Status != PlanStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        plan.Plan.Status.ShouldBe(PlanStatus.Succeeded, plan.Plan.Detail);

        // The import that follows finds the customer, and it has the pack from the start.
        PackCustomerResponse? newco = null;
        for (var attempt = 0; attempt < 600 && newco is null; attempt++)
        {
            await Task.Delay(100, Cancel);
            newco = (await Pack(client, id)).Customers.SingleOrDefault(x => x.Name == "Newco");
        }

        newco.ShouldNotBeNull().ShouldSatisfyAllConditions(x => x.Given.ShouldBeTrue(), x => x.Has.ShouldBe(1));
        var page = await Customer(client, newco!.Id);
        page.Packs!.Single().ShouldBe(new CustomerPackResponse(id, "Premium", Given: true, Items: 4, Has: 1));
        page.Ungiven!.ShouldBeEmpty();
        page.MissingStandard.Count(x => x.Pack == "Premium").ShouldBe(3, "the three reports with no release could not be published");
    }
}
