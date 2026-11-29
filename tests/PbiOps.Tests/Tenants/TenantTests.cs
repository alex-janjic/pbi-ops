using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiOps.Core.Connections;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Tenants;

[Collection(PostgresCollection.Name)]
public sealed class TenantTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<T> Get<T>(HttpClient client, string path) => (await client.GetFromJsonAsync<T>(path, Json, Cancel))!;

    /// <summary>The demo fleet imported as the first tenant, and a real tenant added beside it, which this browser then works in.</summary>
    private static async Task<(HttpClient Owner, Guid Demo, Guid Real)> TwoTenants(FleetServerFactory factory)
    {
        var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        await owner.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        await owner.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Uat.Id } }, Cancel);
        (await owner.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if ((await Get<LatestSyncResponse>(owner, "/api/sync/latest")).Run is { Status: not SyncStatus.Running }) break;
            await Task.Delay(100, Cancel);
        }

        (await owner.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("UAT_", "UAT")]), Cancel)).EnsureSuccessStatusCode();
        var demo = (await Get<List<TenantResponse>>(owner, "/api/tenants")).Single().Id;

        var added = await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ReadOnly", addTenant = true }, Cancel);
        added.StatusCode.ShouldBe(HttpStatusCode.OK);
        var real = (await added.Content.ReadFromJsonAsync<ConnectionResponse>(Json, Cancel))!.Id;
        return (owner, demo, real);
    }

    private static FleetServerFactory Factory(string database) => new(database) { AzureCli = new FakeCredential(token: FakeCredential.Jwt) };

    [Fact]
    public async Task A_further_tenant_is_added_on_purpose_and_each_sees_only_its_own()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync());
        var (owner, demo, real) = await TwoTenants(factory);
        using var _ = owner;

        // The browser works in the tenant it just added, which has nothing yet.
        var tenants = await Get<List<TenantResponse>>(owner, "/api/tenants");
        tenants.Select(x => (x.Id, x.Kind, x.Current)).ShouldBe([(demo, ConnectionKind.Simulator, false), (real, ConnectionKind.AzureCli, true)]);
        tenants[0].Customers.ShouldBe(DemoFleet.UatCustomerCount);
        tenants[1].Name.ShouldBe("Power BI 2");
        (await Get<ConnectionStateResponse>(owner, "/api/connection")).Connection!.Id.ShouldBe(real);
        (await Get<List<CustomerSummaryResponse>>(owner, "/api/customers")).ShouldBeEmpty();
        (await Get<LatestSyncResponse>(owner, "/api/sync/latest")).Run.ShouldBeNull();

        // What is made in a tenant stays in it.
        (await owner.PostAsJsonAsync("/api/alerts", new { name = "Real only", channel = "Email", recipients = new[] { "ops@example.com" }, topics = new[] { "drift" } }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Get<AlertListResponse>(owner, "/api/alerts")).Alerts.ShouldHaveSingleItem();

        (await owner.PostAsync($"/api/tenants/{demo}/select", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Get<ConnectionStateResponse>(owner, "/api/connection")).Connection!.Id.ShouldBe(demo);
        (await Get<List<CustomerSummaryResponse>>(owner, "/api/customers")).Count.ShouldBe(DemoFleet.UatCustomerCount);
        (await Get<AlertListResponse>(owner, "/api/alerts")).Alerts.ShouldBeEmpty();
        (await owner.PostAsync($"/api/tenants/{Guid.NewGuid()}/select", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // A tenant can be renamed by an owner.
        var renamed = await owner.PutAsJsonAsync($"/api/tenants/{real}", new { name = "Contoso production" }, Cancel);
        (await renamed.Content.ReadFromJsonAsync<TenantResponse>(Json, Cancel))!.Name.ShouldBe("Contoso production");
    }

    [Fact]
    public async Task An_api_key_works_in_its_own_tenant_whatever_the_request_says()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync());
        var (owner, demo, real) = await TwoTenants(factory);
        using var _ = owner;

        // A key made while working in the real tenant belongs to it.
        var created = await owner.PostAsJsonAsync("/api/keys", new { name = "Real portal", scope = "Read" }, Cancel);
        var key = (await created.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!;
        using var portal = factory.CreateClient();
        portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        (await Get<List<HostCustomerResponse>>(portal, "/api/v1/customers")).ShouldBeEmpty();

        // Naming the other tenant in the cookie changes nothing for a key.
        using var sneaky = new HttpRequestMessage(HttpMethod.Get, "/api/v1/customers");
        sneaky.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        sneaky.Headers.Add("Cookie", $"{TenantEndpoints.CookieName}={demo}");
        var answer = await (await portal.SendAsync(sneaky, Cancel)).Content.ReadFromJsonAsync<List<HostCustomerResponse>>(Json, Cancel);
        answer.ShouldBeEmpty();

        // A key made in the demo tenant sees the demo's customers, and its list of keys is its own.
        await owner.PostAsync($"/api/tenants/{demo}/select", null, Cancel);
        (await Get<List<ApiKeyResponse>>(owner, "/api/keys")).ShouldBeEmpty();
        var demoKey = (await (await owner.PostAsJsonAsync("/api/keys", new { name = "Demo portal", scope = "Read" }, Cancel))
            .Content.ReadFromJsonAsync<CreatedApiKeyResponse>(Json, Cancel))!;
        using var demoPortal = factory.CreateClient();
        demoPortal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", demoKey.Secret);
        (await Get<List<HostCustomerResponse>>(demoPortal, "/api/v1/customers")).Count.ShouldBe(DemoFleet.UatCustomerCount);
    }

    [Fact]
    public async Task Connecting_again_is_refused_unless_a_tenant_is_added_and_the_same_estate_never_twice()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync());
        var (owner, demo, real) = await TwoTenants(factory);
        using var _ = owner;

        (await owner.PostAsJsonAsync("/api/connection", new { kind = "AzureCli" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var demoAgain = await owner.PostAsJsonAsync("/api/connection", new { kind = "Simulator", addTenant = true }, Cancel);
        demoAgain.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await demoAgain.Content.ReadAsStringAsync(Cancel)).ShouldContain("The demo fleet is connected already.");

        // Disconnecting takes away the tenant being worked in, and only that one.
        (await owner.DeleteAsync("/api/connection", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var left = await Get<List<TenantResponse>>(owner, "/api/tenants");
        left.ShouldHaveSingleItem().ShouldSatisfyAllConditions(x => x.Id.ShouldBe(demo), x => x.Current.ShouldBeTrue());
        (await Get<List<CustomerSummaryResponse>>(owner, "/api/customers")).Count.ShouldBe(DemoFleet.UatCustomerCount);
    }

    [Fact]
    public async Task Nothing_that_belongs_to_a_tenant_can_be_made_before_there_is_one()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync());
        using var owner = factory.CreateClient();
        await owner.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);

        var refused = await owner.PostAsJsonAsync("/api/keys", new { name = "Too early", scope = "Read" }, Cancel);
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync(Cancel)).ShouldContain("Connect Power BI first");
        (await Get<List<TenantResponse>>(owner, "/api/tenants")).ShouldBeEmpty();
    }
}
