using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Customers;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Core.Hosting;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Hosting;

[Collection(PostgresCollection.Name)]
public sealed class HostApiTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private const string Definition = """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
          <ReportParameters>
            <ReportParameter Name="Month"><DataType>DateTime</DataType><Prompt>Month</Prompt></ReportParameter>
            <ReportParameter Name="Region">
              <DataType>String</DataType><Prompt>Region</Prompt><MultiValue>true</MultiValue><AllowBlank>true</AllowBlank>
              <DefaultValue><Values><Value>North</Value></Values></DefaultValue>
              <ValidValues><ParameterValues>
                <ParameterValue><Value>North</Value><Label>The north</Label></ParameterValue>
                <ParameterValue><Value>South</Value></ParameterValue>
              </ParameterValues></ValidValues>
            </ReportParameter>
            <ReportParameter Name="TenantId"><DataType>Integer</DataType><Hidden>true</Hidden><Nullable>true</Nullable></ReportParameter>
          </ReportParameters>
          <Body />
        </Report>
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The owner, signed in, with the demo UAT fleet imported and customers confirmed.</summary>
    /// <param name="connect">False to leave it unconnected, for a test that connects something else.</param>
    private static async Task<HttpClient> Owner(FleetServerFactory factory, bool demoFleet = true, bool connect = true)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        if (!connect) return client;

        // A key belongs to a tenant, so there is always one.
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

    private static async Task<(HttpClient Client, CreatedApiKeyResponse Key)> WithKey(FleetServerFactory factory, HttpClient owner, string scope = "Read", string name = "The portal")
    {
        var created = await owner.PostAsJsonAsync("/api/keys", new { name, scope }, Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var key = (await created.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!;
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        return (client, key);
    }

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    [Fact]
    public async Task A_key_is_shown_once_and_only_its_hash_is_kept()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory, demoFleet: false);

        var (_, created) = await WithKey(factory, owner, "Manage", "  Nightly pipeline ");

        created.Secret.ShouldStartWith("pbiops_");
        created.Secret.Length.ShouldBe(ApiKey.Marker.Length + 64);
        (created.Key.Name, created.Key.Scope, created.Key.Prefix, created.Key.CreatedBy, created.Key.LastUsedAt)
            .ShouldBe(("Nightly pipeline", ApiKeyScope.Manage, created.Secret[..(ApiKey.Marker.Length + 6)], "owner@example.com", null));

        var listed = await owner.GetStringAsync("/api/keys", Cancel);
        listed.ShouldContain(created.Key.Prefix);
        listed.ShouldNotContain(created.Secret);
        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().ApiKeys.AsNoTracking().SingleAsync(Cancel);
        (stored.Hash, stored.Hash.Length).ShouldBe((ApiKey.HashOf(created.Secret), 64));

        (await owner.PostAsJsonAsync("/api/keys", new { name = "", scope = "Read" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PostAsJsonAsync("/api/keys", new { name = "No scope" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Keys_are_for_owners_to_manage()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory, demoFleet: false);
        await owner.PostAsJsonAsync("/api/operators", new { email = "operator@example.com", role = "Operator", password = "a first long password" }, Cancel);
        using var op = factory.CreateClient();
        await op.PostAsJsonAsync("/api/session", new SignInRequest("operator@example.com", "a first long password"), Cancel);

        (await op.GetAsync("/api/keys", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await op.PostAsJsonAsync("/api/keys", new { name = "x", scope = "Read" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync("/api/keys", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_key_opens_the_host_api_and_nothing_else_and_stops_working_when_revoked()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var (client, key) = await WithKey(factory, owner);
        using var _ = client;

        (await client.GetAsync("/api/v1/status", Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        // The admin API takes an operator's session only.
        foreach (var path in new[] { "/api/customers", "/api/keys", "/api/operators", "/api/plans", "/api/audit" })
        {
            (await client.GetAsync(path, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        // And the host API takes a key only: an operator's session does not open it, nor does anything shaped unlike a key.
        (await owner.GetAsync("/api/v1/status", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        foreach (var bearer in new[] { "", "not-a-key", "pbiops_" + new string('0', 64), key.Secret[..^1] })
        {
            using var wrong = factory.CreateClient();
            if (bearer.Length > 0) wrong.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            (await wrong.GetAsync("/api/v1/status", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, bearer);
        }

        (await Get<List<ApiKeyResponse>>(owner, "/api/keys")).Single().LastUsedAt.ShouldNotBeNull();
        (await owner.DeleteAsync($"/api/keys/{key.Key.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync("/api/v1/status", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_product_showing_the_reports_finds_a_customers_reports_by_name()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var (client, _) = await WithKey(factory, owner);
        using var __ = client;

        var status = await Get<HostStatusResponse>(client, "/api/v1/status");
        var customers = await Get<List<HostCustomerResponse>>(client, "/api/v1/customers");
        var first = customers[0];
        var detail = await Get<HostCustomerDetailResponse>(client, $"/api/v1/customers/{first.Key.ToUpperInvariant()}");
        var byId = await Get<HostCustomerDetailResponse>(client, $"/api/v1/customers/{first.Id}");

        (status.Connected, status.ActionsLocked, status.Customers, status.LastImportAt.HasValue).ShouldBe((true, false, DemoFleet.UatCustomerCount, true));
        customers.Count.ShouldBe(DemoFleet.UatCustomerCount);
        customers.Select(x => x.Key).ShouldBe(customers.Select(x => x.Key).Order());
        customers.ShouldAllBe(x => x.Key == x.Name.ToLowerInvariant());
        // The same health the admin UI shows.
        var admin = await Get<List<CustomerSummaryResponse>>(owner, "/api/customers");
        customers.ToDictionary(x => x.Id, x => x.Health).ShouldBe(admin.ToDictionary(x => x.Id, x => x.Status), ignoreOrder: true);

        first.Workspaces.ShouldHaveSingleItem();
        byId.Customer.ShouldBe(detail.Customer with { Workspaces = byId.Customer.Workspaces, Packs = byId.Customer.Packs });
        byId.Customer.Packs.ShouldBeEmpty();
        detail.Reports.ShouldNotBeEmpty();
        var paginated = detail.Reports.First(x => x.Kind == ReportKind.Paginated);
        var interactive = detail.Reports.First(x => x.Kind == ReportKind.PowerBi);
        paginated.EmbedUrl.ShouldBe($"https://app.powerbi.com/rdlEmbed?reportId={paginated.Id}&groupId={paginated.WorkspaceId}");
        interactive.EmbedUrl.ShouldBe($"https://app.powerbi.com/reportEmbed?reportId={interactive.Id}&groupId={interactive.WorkspaceId}");
        (paginated.SemanticModelId, interactive.SemanticModelId.HasValue).ShouldBe((null, true));

        var named = await Get<List<HostReportResponse>>(client, $"/api/v1/customers/{first.Key}/reports?name={Uri.EscapeDataString(paginated.Name)}");
        named.ShouldHaveSingleItem().Id.ShouldBe(paginated.Id);
        (await Get<List<HostReportResponse>>(client, $"/api/v1/customers/{first.Key}/reports?name=No-Such-Report")).ShouldBeEmpty();
        (await client.GetAsync("/api/v1/customers/nobody-by-that-name", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var findings = await Get<List<HostFindingResponse>>(client, "/api/v1/findings");
        findings.ShouldNotBeEmpty();
        var withFinding = findings.First(x => x.Customer != null).Customer!;
        (await Get<List<HostFindingResponse>>(client, $"/api/v1/findings?customer={withFinding}")).ShouldAllBe(x => x.Customer == withFinding);
    }

    [Fact]
    public async Task In_the_demo_fleet_a_token_and_an_export_can_be_had_for_a_customers_own_report_only()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var (client, _) = await WithKey(factory, owner);
        using var __ = client;
        var customers = await Get<List<HostCustomerResponse>>(client, "/api/v1/customers");
        var (mine, other) = (customers[0], customers[1]);
        var reports = await Get<List<HostReportResponse>>(client, $"/api/v1/customers/{mine.Key}/reports");
        var paginated = reports.First(x => x.Kind == ReportKind.Paginated);
        var interactive = reports.First(x => x.Kind == ReportKind.PowerBi);
        var report = $"/api/v1/customers/{mine.Key}/reports/{paginated.Id}";

        var token = await client.PostAsJsonAsync($"{report}/embed-token", new { username = "person@example.test", roles = new[] { "Sales" }, lifetimeMinutes = 15 }, Cancel);
        token.StatusCode.ShouldBe(HttpStatusCode.OK);
        var grant = (await token.Content.ReadFromJsonAsync<EmbedTokenResponse>(Json, Cancel))!;
        grant.Token.ShouldStartWith("simulated.");
        (grant.ReportId, grant.EmbedUrl).ShouldBe((paginated.Id, paginated.EmbedUrl));
        (grant.ExpiresAt - DateTimeOffset.UtcNow).TotalMinutes.ShouldBeInRange(13, 16);
        // With nothing to say about who is looking, an empty object is enough.
        (await client.PostAsJsonAsync($"{report}/embed-token", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // One customer's report cannot be reached by naming another customer.
        foreach (var path in new[] { "embed-token", "exports" })
        {
            (await client.PostAsJsonAsync($"/api/v1/customers/{other.Key}/reports/{paginated.Id}/{path}", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await client.GetAsync($"/api/v1/customers/{other.Key}/reports/{paginated.Id}/parameters", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"{report}/embed-token", new { lifetimeMinutes = 0 }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // An export is started, followed until it is done, and fetched.
        var started = await client.PostAsJsonAsync($"{report}/exports", new { format = "xlsx", parameters = new[] { new { name = "Month", value = "2026-11" } } }, Cancel);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var export = (await started.Content.ReadFromJsonAsync<ExportResponse>(Json, Cancel))!;
        export.Status.ShouldBe(ExportStatus.Running);
        (await client.GetAsync($"{report}/exports/{export.Id}/file", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var done = await Get<ExportResponse>(client, started.Headers.Location!.ToString());
        (done.Status, done.PercentComplete, done.FileExtension).ShouldBe((ExportStatus.Succeeded, 100, ".xlsx"));
        var file = await client.GetAsync($"{report}/exports/{export.Id}/file", Cancel);
        (await file.Content.ReadAsStringAsync(Cancel)).ShouldContain("Month = 2026-11");
        file.Content.Headers.ContentDisposition!.FileName.ShouldBe($"{paginated.Name}.xlsx");

        (await client.GetAsync($"{report}/exports/no-such-export", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var wrongFormat = await client.PostAsJsonAsync($"/api/v1/customers/{mine.Key}/reports/{interactive.Id}/exports", new { format = "XLSX" }, Cancel);
        (await wrongFormat.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["format"].ShouldBe(["A Power BI report can be exported as PDF, PPTX, PNG."]);
        (await client.PostAsJsonAsync($"{report}/exports", new { parameters = new[] { new { name = "", value = "x" } } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // What was handed out is counted as use of the report, today: two tokens and one export. What was refused is not.
        await using var scope = factory.Services.CreateAsyncScope();
        var counted = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().ReportUsage.AsNoTracking()
            .Where(x => x.Embeds + x.Exports > 0).ToListAsync(Cancel);
        counted.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.ReportId.ShouldBe(paginated.Id),
            x => x.Day.ShouldBe(Core.Usage.UsagePeriod.Today(DateTimeOffset.UtcNow)),
            x => (x.Views, x.Embeds, x.Exports).ShouldBe((0, 2, 1)));
    }

    [Fact]
    public async Task A_paginated_reports_parameters_are_read_from_its_uploaded_definition()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var (client, _) = await WithKey(factory, owner);
        using var __ = client;
        var customer = (await Get<List<HostCustomerResponse>>(client, "/api/v1/customers"))[0];
        var reports = await Get<List<HostReportResponse>>(client, $"/api/v1/customers/{customer.Key}/reports");
        var paginated = reports.First(x => x.Kind == ReportKind.Paginated);
        var interactive = reports.First(x => x.Kind == ReportKind.PowerBi);
        var path = $"/api/v1/customers/{customer.Key}/reports/{paginated.Id}/parameters";

        var unknown = await client.GetAsync(path, Cancel);
        var body = new ByteArrayContent(Encoding.UTF8.GetBytes(Definition.Trim())) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        (await owner.PostAsync($"/api/releases?fileName={Uri.EscapeDataString(paginated.Name)}.rdl&version=7", body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var known = await Get<ReportParametersResponse>(client, path);

        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unknown.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("The parameters of this report are not known.");
        known.Release.ShouldBe("7");
        known.Parameters.Select(x => (x.Name, x.DataType, x.Prompt, x.Nullable, x.AllowBlank, x.MultiValue, x.Hidden)).ShouldBe(
        [
            ("Month", "DateTime", "Month", false, false, false, false),
            ("Region", "String", "Region", false, true, true, false),
            ("TenantId", "Integer", null, true, false, false, true),
        ]);
        known.Parameters[1].DefaultValues.ShouldBe(["North"]);
        known.Parameters[1].AllowedValues.ShouldBe([new ParameterChoice("North", "The north"), new ParameterChoice("South", null)]);
        (await client.GetAsync($"/api/v1/customers/{customer.Key}/reports/{interactive.Id}/parameters", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_a_key_that_may_manage_can_start_an_import_and_what_a_key_does_is_in_the_audit_log()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var (reader, _) = await WithKey(factory, owner, "Read", "The portal");
        var (manager, _) = await WithKey(factory, owner, "Manage", "Nightly pipeline");
        using var a = reader;
        using var b = manager;

        var refused = await reader.PostAsync("/api/v1/imports", null, Cancel);
        var started = await manager.PostAsync("/api/v1/imports", null, Cancel);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Get<LatestSyncResponse>(reader, "/api/v1/imports/latest")).Run.ShouldNotBeNull();

        var audit = await Get<AuditResponse>(owner, "/api/audit");
        audit.Events.Where(x => x.Action == "HostStartImport").Select(x => (x.Actor, x.Status)).ShouldBe([("key: Nightly pipeline", 202), ("key: The portal", 403)]);
    }

    [Fact]
    public async Task On_a_real_connection_no_token_and_no_export_can_be_had_and_nothing_is_sent()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };
        using var owner = await Owner(factory, demoFleet: false, connect: false);
        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A customer with one report, as an import would have left it.
        Guid reportId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
            var connection = await db.Connections.SingleAsync(Cancel);
            var customer = Customer.Create(connection.Id, "alder", "Alder", DateTimeOffset.UtcNow);
            var run = Guid.NewGuid();
            var statement = new ReportInfo(Guid.NewGuid(), "Statement", ReportKind.Paginated, null, null);
            var workspace = Workspace.Create(connection.Id, new WorkspaceInfo(Guid.NewGuid(), Guid.NewGuid(), "ACME-PROD-Alder", "Active", [statement], [], []), run);
            workspace.AssignTo(customer.Id, "PROD");
            db.AddRange(customer, workspace, Report.Create(workspace.Id, statement, run));
            await db.SaveChangesAsync(Cancel);
            reportId = statement.Id;
        }

        var (client, _) = await WithKey(factory, owner);
        using var __ = client;
        async Task<int> Sent()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.CountAsync(Cancel);
        }

        var before = await Sent();
        var report = $"/api/v1/customers/alder/reports/{reportId}";

        // The customer and its report are there to be read.
        (await Get<HostCustomerDetailResponse>(client, "/api/v1/customers/alder")).Reports.ShouldHaveSingleItem().Id.ShouldBe(reportId);
        (await Get<HostStatusResponse>(client, "/api/v1/status")).ActionsLocked.ShouldBeTrue();

        foreach (var response in new[]
        {
            await client.PostAsJsonAsync($"{report}/embed-token", new { }, Cancel),
            await client.PostAsJsonAsync($"{report}/exports", new { format = "PDF" }, Cancel),
            await client.GetAsync($"{report}/exports/anything", Cancel),
            await client.GetAsync($"{report}/exports/anything/file", Cancel),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Locked);
            var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
            (problem.Title, problem.Detail!.StartsWith("This connection is read-only.")).ShouldBe(("Embed tokens and exports are locked.", true));
        }

        (await Sent()).ShouldBe(before);
        await using var services = factory.Services.CreateAsyncScope();
        var stored = await services.ServiceProvider.GetRequiredService<FleetDbContext>().Connections.AsNoTracking().SingleAsync(Cancel);
        (await factory.Services.GetRequiredService<IHostActionsFactory>().TryCreateAsync(stored, Guid.NewGuid(), Cancel)).ShouldBeNull();
    }

    [Fact]
    public void A_report_definition_that_is_not_one_yields_no_parameters_and_fetches_nothing()
    {
        ReportParameters.Read(Encoding.UTF8.GetBytes("not xml")).ShouldBeEmpty();
        ReportParameters.Read(Encoding.UTF8.GetBytes("<Report><Body/></Report>")).ShouldBeEmpty();
        ReportParameters.Read(Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><Report><ReportParameters><ReportParameter Name=\"&x;\"/></ReportParameters></Report>"))
            .ShouldBeEmpty();
        // An older schema version reads the same way.
        ReportParameters.Read(Encoding.UTF8.GetBytes(Definition.Replace("2016/01", "2008/01"))).Count.ShouldBe(3);
    }
}
