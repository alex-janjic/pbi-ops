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

namespace PbiOps.Tests.Changes;

[Collection(PostgresCollection.Name)]
public sealed class ReleaseApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");
    private static readonly byte[] Pbix = [(byte)'P', (byte)'K', 3, 4, 1, 2, 3, 4, 5, 6];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Signed in, demo UAT capacity imported, customers confirmed.</summary>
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

    private static Task<HttpResponseMessage> Upload(HttpClient client, string fileName, byte[] content, string? name = null, string? version = null)
    {
        var query = $"fileName={Uri.EscapeDataString(fileName)}"
            + (name is null ? "" : $"&name={Uri.EscapeDataString(name)}") + (version is null ? "" : $"&version={Uri.EscapeDataString(version)}");
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync($"/api/releases?{query}", body, Cancel);
    }

    private static async Task<ReleaseResponse> Uploaded(HttpClient client, string fileName, byte[] content, string? name = null, string? version = null)
    {
        var response = await Upload(client, fileName, content, name, version);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
    }

    private static async Task<ReleaseListResponse> Releases(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<ReleaseListResponse>($"/api/releases{query}", Json, Cancel))!;

    private static async Task<PlanResponse> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/plans", body, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<PlanResponse>(Json, Cancel))!;
    }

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

    private static async Task<CatalogResponse> Catalog(HttpClient client) =>
        (await client.GetFromJsonAsync<CatalogResponse>("/api/catalog", Json, Cancel))!;

    [Theory]
    [InlineData("GET", "/api/releases")]
    [InlineData("POST", "/api/releases?fileName=a.rdl")]
    [InlineData("GET", "/api/releases/0198a000-0000-7000-8000-000000000000/file")]
    [InlineData("DELETE", "/api/releases/0198a000-0000-7000-8000-000000000000")]
    public async Task Every_release_endpoint_needs_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = new ByteArrayContent(Rdl) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_uploaded_file_becomes_a_release_and_comes_back_byte_for_byte()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);

        var first = await Uploaded(client, "Standard-Sales-Summary.rdl", Rdl);
        var second = await Uploaded(client, "anything.rdl", [.. Rdl, (byte)' '], name: "Standard-Sales-Summary", version: "2026.11");
        var other = await Uploaded(client, "Sales-Analysis.pbix", Pbix);

        // The item is the file's name unless said otherwise; the version is the next free number unless given.
        (first.Name, first.Kind, first.Version, first.FileName, first.Size, first.UploadedBy)
            .ShouldBe(("Standard-Sales-Summary", CatalogKind.PaginatedReport, "1", "Standard-Sales-Summary.rdl", Rdl.LongLength, "owner@example.com"));
        first.Sha256.ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Rdl)));
        (second.Version, second.Name, other.Kind, other.Version).ShouldBe(("2026.11", "Standard-Sales-Summary", CatalogKind.PowerBiReport, "1"));

        var all = await Releases(client);
        all.MaximumBytes.ShouldBe(ReleaseEndpoints.DefaultMaximumBytes);
        all.Releases.Select(x => x.Id).ShouldBe([other.Id, second.Id, first.Id]);
        // The newest release of an item is the one plans publish.
        all.Releases.Select(x => x.Latest).ShouldBe([true, true, false]);
        (await Releases(client, "?name=Standard-Sales-Summary&kind=PaginatedReport")).Releases.Select(x => x.Version).ShouldBe(["2026.11", "1"]);

        var file = await client.GetAsync($"/api/releases/{first.Id}/file", Cancel);
        (await file.Content.ReadAsByteArrayAsync(Cancel)).ShouldBe(Rdl);
        file.Content.Headers.ContentDisposition!.FileName.ShouldBe("Standard-Sales-Summary.rdl");

        // A third upload without a version takes the next number that is free.
        (await Uploaded(client, "Standard-Sales-Summary.rdl", Rdl)).Version.ShouldBe("2");
        (await client.DeleteAsync($"/api/releases/{first.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync($"/api/releases/{first.Id}/file", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task What_is_not_a_report_file_is_refused()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Settings = { ["Releases:MaximumBytes"] = "2048" } };
        using var client = await DemoFleetClient(factory);

        async Task<IDictionary<string, string[]>> Refused(string fileName, byte[] content, string? version = null)
        {
            var response = await Upload(client, fileName, content, version: version);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused("notes.txt", Rdl))["file"][0].ShouldStartWith("Upload a .rdl file");
        (await Refused("Sales.pbix", Rdl))["file"][0].ShouldStartWith("This is not a Power BI report file");
        (await Refused("Statement.rdl", []))["file"].ShouldBe(["The file is empty."]);
        (await Refused("", Rdl)).Keys.ShouldContain("fileName");
        (await Refused("Statement.rdl", Rdl, new string('9', 51))).Keys.ShouldBe(["version"]);

        // The limit holds whatever the file is.
        var large = await Upload(client, "Statement.rdl", [.. Rdl, .. new byte[4096]]);
        large.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await large.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("The file is too large.");

        // A path in the file name is dropped: only the name is kept.
        (await Uploaded(client, "../../etc/Statement.rdl", Rdl)).FileName.ShouldBe("Statement.rdl");
        (await Upload(client, "Statement.rdl", Rdl, version: "1")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Releases(client)).Releases.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_release_rolled_out_in_the_demo_fleet_reaches_the_customers_that_lacked_the_report()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var catalog = await Catalog(client);
        // A standard paginated report that some customers lack.
        var item = catalog.Items.First(x => x.IsStandard && x.Kind == CatalogKind.PaginatedReport && x.Customers < catalog.PopulatedCustomers);
        var release = await Uploaded(client, $"{item.Name}.rdl", Rdl, version: "2.0");

        var update = await Create(client, new { kind = "Rollout", rollout = new { releaseId = release.Id } });
        var everyone = await Create(client, new { kind = "Rollout", rollout = new { releaseId = release.Id, target = "EveryCustomer", firstWave = 2, waveSize = 20, pauseAfterFirstWave = true } });

        update.Plan.Title.ShouldBe($"Roll out {item.Name} 2.0 to {item.Customers} customers");
        (update.Plan.Kind, update.Destructive).ShouldBe((PlanKind.Rollout, 0));
        everyone.Plan.Title.ShouldBe($"Roll out {item.Name} 2.0 to {DemoFleet.UatCustomerCount} customers");
        everyone.Plan.Waves.ShouldBe(4);
        everyone.Steps.Where(x => x.Action == "publish-item").GroupBy(x => x.Wave).Select(g => g.Count()).ShouldBe([2, 20, 20, 18]);
        everyone.Steps.ShouldAllBe(x => x.Customer != null);
        var adds = everyone.Steps.Count(x => x.Summary.StartsWith("Publish paginated report"));
        adds.ShouldBe(DemoFleet.UatCustomerCount - item.Customers);
        everyone.Notes[0].ShouldBe($"{adds} customers get this item for the first time. The others have it replaced.");

        // A release that a plan would publish cannot be deleted from under it.
        (await client.DeleteAsync($"/api/releases/{release.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.DeleteAsync($"/api/plans/{update.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // It stops after the first wave and waits for a person.
        (await client.PostAsync($"/api/plans/{everyone.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var paused = await WaitUntilStopped(client, everyone.Plan.Id);
        (paused.Plan.Status, paused.Plan.Detail, paused.CanContinue).ShouldBe((PlanStatus.Paused, "The first wave is done. Check it, then continue with the rest.", true));
        paused.Steps.Where(x => x.Wave == 1).ShouldAllBe(x => x.Status == ChangeStepStatus.Done);
        paused.Steps.Where(x => x.Wave > 1).ShouldAllBe(x => x.Status == ChangeStepStatus.Pending);

        (await client.PostAsync($"/api/plans/{everyone.Plan.Id}/continue", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var done = await WaitUntilStopped(client, everyone.Plan.Id);
        (done.Plan.Status, done.Plan.Failed, done.Plan.Done).ShouldBe((PlanStatus.Succeeded, 0, done.Plan.Steps));

        // After the import that follows, every customer with a populated workspace has the report.
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var now = (await Catalog(client)).Items.Single(x => x.Name == item.Name && x.Kind == item.Kind);
            if (now.Customers == DemoFleet.UatCustomerCount) break;
            attempt.ShouldBeLessThan(599, "the import after the rollout never showed the report everywhere");
            await Task.Delay(100, Cancel);
        }

        var findings = (await client.GetFromJsonAsync<FindingsResponse>("/api/findings", Json, Cancel))!;
        findings.Findings.Where(x => x.Rule == FindingRules.MissingStandard).ShouldAllBe(x => !x.Text.Contains(item.Name));
        // The record of the rollout outlives the release's usefulness: a finished plan no longer holds the file.
        (await client.DeleteAsync($"/api/releases/{release.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Once_reports_have_releases_onboarding_publishes_them()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var catalog = await Catalog(client);
        var paginated = catalog.Items.First(x => x.IsStandard && x.Kind == CatalogKind.PaginatedReport);
        var interactive = catalog.Items.First(x => x.IsStandard && x.Kind == CatalogKind.PowerBiReport);
        await Uploaded(client, $"{paginated.Name}.rdl", Rdl);
        await Uploaded(client, $"{interactive.Name}.pbix", Pbix);

        var options = (await client.GetFromJsonAsync<PlanOptionsResponse>("/api/plans/options", Json, Cancel))!;
        var plan = await Create(client, new { kind = "Onboard", onboard = new { name = "Newco" } });

        options.ReleasedReports.ShouldBe(2);
        plan.Steps.Where(x => x.Action == "publish-item").Select(x => x.Summary).ShouldBe(
        [
            $"Publish paginated report {paginated.Name}, release 1, to UAT_Newco.",
            $"Publish report {interactive.Name}, release 1, to UAT_Newco.",
        ]);
        // Each is pointed at the connection of its kind that the plan creates.
        plan.Steps.Where(x => x.Action == "bind-to-connection").Select(x => x.Summary).ShouldBe(
        [
            $"Point paginated report {paginated.Name} in UAT_Newco at connection UAT_Newco-Reports.",
            $"Point semantic model {interactive.Name} in UAT_Newco at connection UAT_Newco-Warehouse.",
        ]);

        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var done = await WaitUntilStopped(client, plan.Plan.Id);
        (done.Plan.Status, done.Plan.Failed).ShouldBe((PlanStatus.Succeeded, 0));

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var customers = (await client.GetFromJsonAsync<List<CustomerSummaryResponse>>("/api/customers", Json, Cancel))!;
            if (customers.SingleOrDefault(x => x.Name == "Newco") is { Reports: 2, SemanticModels: 1 }) break;
            attempt.ShouldBeLessThan(599, "the new customer never showed up with its two reports and one model");
            await Task.Delay(100, Cancel);
        }
    }

    [Fact]
    public async Task A_report_no_customer_has_is_in_the_catalog_once_a_release_is_uploaded_and_can_be_rolled_out()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        var before = await Catalog(client);
        const string address = "/api/catalog/item?name=Brand-New-Report&kind=PaginatedReport";
        (await client.GetAsync(address, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var release = await Uploaded(client, "Brand-New-Report.rdl", Rdl);
        // A release of something customers have already does not make that item a new one.
        var existing = before.Items.First(x => x.Kind == CatalogKind.PaginatedReport);
        await Uploaded(client, $"{existing.Name}.rdl", Rdl);

        var after = await Catalog(client);
        var added = after.Items.Where(x => x.UploadedOnly).ShouldHaveSingleItem();
        (added.Name, added.Kind, added.Customers, added.Missing, added.IsStandard, added.Decided, added.CommonDay).ShouldBe(
            ("Brand-New-Report", CatalogKind.PaginatedReport, 0, before.PopulatedCustomers, false, false, null));
        // Everything worked out from what customers have is as it was: the same items, the same standard set.
        after.Items.Where(x => !x.UploadedOnly).ToList().ShouldBeEquivalentTo(before.Items.ToList());
        (after.StandardItems, after.PopulatedCustomers, after.Customers).ShouldBe((before.StandardItems, before.PopulatedCustomers, before.Customers));
        // It is listed with its kind, after the items customers have.
        after.Items.Where(x => x.Kind == CatalogKind.PaginatedReport).Last().ShouldBeEquivalentTo(added);

        var detail = (await client.GetFromJsonAsync<CatalogItemDetailResponse>(address, Json, Cancel))!;
        detail.Item.ShouldBeEquivalentTo(added);
        detail.MissingFrom.Count.ShouldBe(after.Customers);
        detail.Days.ShouldBeEmpty();

        // Nobody has it, so there is nothing to update; it can go to one customer, or to all of them.
        var update = await client.PostAsJsonAsync("/api/plans", new { kind = "Rollout", rollout = new { releaseId = release.Id } }, Cancel);
        update.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await update.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["target"].ShouldBe(
            ["No customer has this item, so there is nothing to update. Roll it out to one customer or to every customer instead."]);
        var customer = detail.MissingFrom[0];
        var one = await Create(client, new { kind = "Rollout", customerId = customer.Id, rollout = new { releaseId = release.Id } });
        var everyone = await Create(client, new { kind = "Rollout", rollout = new { releaseId = release.Id, target = "EveryCustomer" } });
        (one.Plan.Title, one.Notes[0]).ShouldBe(("Roll out Brand-New-Report 1 to 1 customer", "1 customer gets this item for the first time."));
        one.Steps.ShouldAllBe(x => x.CustomerName == customer.Name);
        (everyone.Plan.Title, everyone.Notes[0]).ShouldBe((
            $"Roll out Brand-New-Report 1 to {DemoFleet.UatCustomerCount} customers",
            $"{DemoFleet.UatCustomerCount} customers get this item for the first time."));
        (await client.DeleteAsync($"/api/plans/{everyone.Plan.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Once one customer has it, it is an item like any other: one customer has it, and it is no longer only uploaded.
        (await client.PostAsync($"/api/plans/{one.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await WaitUntilStopped(client, one.Plan.Id)).Plan.Status.ShouldBe(PlanStatus.Succeeded);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var now = (await Catalog(client)).Items.Single(x => x.Name == "Brand-New-Report");
            if (now is { Customers: 1, UploadedOnly: false }) break;
            attempt.ShouldBeLessThan(599, "the import after the rollout never showed the new report at its one customer");
            await Task.Delay(100, Cancel);
        }

        (await Catalog(client)).StandardItems.ShouldBe(before.StandardItems);
    }

    [Fact]
    public async Task A_report_no_customer_has_leaves_the_catalog_with_its_last_release()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await DemoFleetClient(factory);
        const string address = "/api/catalog/item?name=Short-Lived&kind=PowerBiReport";
        var first = await Uploaded(client, "Short-Lived.pbix", Pbix);
        var second = await Uploaded(client, "Short-Lived.pbix", Pbix);

        // Two releases are still one item.
        (await Catalog(client)).Items.Where(x => x.UploadedOnly).ShouldHaveSingleItem().Kind.ShouldBe(CatalogKind.PowerBiReport);
        (await client.DeleteAsync($"/api/releases/{first.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync(address, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.DeleteAsync($"/api/releases/{second.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync(address, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Catalog(client)).Items.ShouldAllBe(x => !x.UploadedOnly);
    }
}
