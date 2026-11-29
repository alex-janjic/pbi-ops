using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Catalog;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;

namespace PbiOps.Tests.Catalog;

[Collection(PostgresCollection.Name)]
public sealed class PromoteApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A report a demo customer built for itself.</summary>
    private static readonly (string Customer, ReportInfo Report) Custom = DemoFleet.Workspaces(DemoFleet.Uat.Id)
        .Where(x => x.Reports.Any(r => r.Name.StartsWith(DemoFleet.OwnReportPrefix, StringComparison.Ordinal)))
        .Select(x => (x.Name["UAT_".Length..], x.Reports.First(r => r.Name.StartsWith(DemoFleet.OwnReportPrefix, StringComparison.Ordinal))))
        .First();

    private static async Task<HttpClient> ImportedClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel);
            if (latest!.Run!.Status != SyncStatus.Running) break;
            await Task.Delay(100, Cancel);
        }

        (await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel))
            .EnsureSuccessStatusCode();
        return client;
    }

    private static Task<HttpResponseMessage> Promote(HttpClient client, Guid reportId, string query = "", byte[]? file = null)
    {
        var content = new ByteArrayContent(file ?? []);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync($"/api/catalog/promote/{reportId}{query}", content, Cancel);
    }

    [Fact]
    public async Task A_customers_paginated_report_is_fetched_made_a_release_and_ruled_standard_with_nothing_published()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        var (customer, report) = Custom;

        var preview = (await client.GetFromJsonAsync<PromotionResponse>($"/api/catalog/promote/{report.Id}", Json, Cancel))!;
        (preview.Report, preview.Customer.Name, preview.CanFetch).ShouldBe((report.Name, customer, true));
        // It is in the catalog as something one customer has, and is not standard.
        (preview.Item.Exists, preview.Item.IsStandard, preview.Item.Customers, preview.Item.Releases).ShouldBe((true, false, 1, 0));

        var promoted = await Promote(client, report.Id);
        promoted.StatusCode.ShouldBe(HttpStatusCode.Created);
        var release = (await promoted.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        (release.Name, release.Kind, release.Version, release.FileName, release.PromotedFrom)
            .ShouldBe((report.Name, CatalogKind.PaginatedReport, "1", $"{report.Name}.rdl", $"{customer}: {report.Name}"));
        (await client.GetByteArrayAsync($"/api/releases/{release.Id}/file", Cancel)).ShouldBe(DemoFleet.Definition(report.Name));

        // It is standard now, and every customer lacks it: a rollout of it reaches them all.
        var after = (await client.GetFromJsonAsync<PromotionResponse>($"/api/catalog/promote/{report.Id}", Json, Cancel))!;
        (after.Item.Exists, after.Item.IsStandard, after.Item.Releases).ShouldBe((true, true, 1));
        (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!.Plans.ShouldBeEmpty();

        // Promoted again, it is the item's next release.
        var again = (await (await Promote(client, report.Id)).Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        again.Version.ShouldBe("2");
    }

    [Fact]
    public async Task A_power_bi_reports_file_is_never_fetched_and_an_uploaded_one_must_be_of_the_same_kind()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await ImportedClient(factory);
        var main = DemoFleet.Workspaces(DemoFleet.Uat.Id).First(x => x.Reports.Count > 0);
        var interactive = main.Reports.First(x => x.Kind == ReportKind.PowerBi);

        (await client.GetFromJsonAsync<PromotionResponse>($"/api/catalog/promote/{interactive.Id}", Json, Cancel))!.CanFetch.ShouldBeFalse();

        var refused = await Promote(client, interactive.Id);
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["file"].Single().ShouldStartWith("A Power BI report's file is not fetched");

        var wrongKind = await Promote(client, interactive.Id, "?fileName=Sales.rdl", Encoding.UTF8.GetBytes("<Report><Body /></Report>"));
        (await wrongKind.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["file"].ShouldBe(["This is a Power BI report: upload its .pbix file."]);

        var uploaded = await Promote(client, interactive.Id, "?fileName=Sales.pbix&name=Sales-Standard&version=2026.11", [(byte)'P', (byte)'K', 3, 4, 20, 0]);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created);
        var release = (await uploaded.Content.ReadFromJsonAsync<ReleaseResponse>(Json, Cancel))!;
        (release.Name, release.Version, release.Kind).ShouldBe(("Sales-Standard", "2026.11", CatalogKind.PowerBiReport));

        (await Promote(client, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/catalog/promote/{Guid.NewGuid()}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
