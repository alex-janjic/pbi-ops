using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.Simulator;
using PbiOps.Tests.Fleet;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;

namespace PbiOps.Tests;

[Collection(PostgresCollection.Name)]
public sealed class ConnectionTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> SignedInClient(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync(
            "/api/setup/owner",
            new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"),
            Cancel);
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        return client;
    }

    private static Task<HttpResponseMessage> Connect(HttpClient client, object? body = null) =>
        client.PostAsJsonAsync("/api/connection", body ?? new { kind = "Simulator" }, Cancel);

    private static async Task<ConnectionResponse?> Current(HttpClient client) =>
        (await client.GetFromJsonAsync<ConnectionStateResponse>("/api/connection", Json, Cancel))!.Connection;

    [Theory]
    [InlineData("GET", "/api/connection")]
    [InlineData("POST", "/api/connection")]
    [InlineData("POST", "/api/connection/check")]
    [InlineData("DELETE", "/api/connection")]
    [InlineData("GET", "/api/connection/capacities")]
    public async Task Every_connection_endpoint_needs_a_signed_in_operator(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = JsonContent.Create(new { kind = "Simulator" });

        (await client.SendAsync(request, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_new_installation_is_not_connected()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        (await Current(client)).ShouldBeNull();
        (await client.GetAsync("/api/connection/capacities", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsync("/api/connection/check", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Connecting_the_demo_fleet_checks_it_and_reports_it_ready()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var response = await Connect(client);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var connection = await Current(client);
        connection.ShouldNotBeNull();
        connection.Kind.ShouldBe(ConnectionKind.Simulator);
        connection.Mode.ShouldBe(ConnectionMode.ReadWrite);
        connection.IsReady.ShouldBeTrue();
        connection.CheckedAt.ShouldNotBeNull();
        connection.Capabilities.Select(x => x.Key).Order().ShouldBe(Capability.All.Order());
        connection.Capabilities.ShouldAllBe(x => x.Status == CapabilityStatus.Ok);
    }

    [Fact]
    public async Task Enums_travel_as_names()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        var raw = await client.GetStringAsync("/api/connection", Cancel);

        raw.ShouldContain("\"kind\":\"Simulator\"");
        raw.ShouldContain("\"mode\":\"ReadWrite\"");
        raw.ShouldContain("\"status\":\"Ok\"");
    }

    [Fact]
    public async Task A_second_connection_is_refused()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        (await Connect(client)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Connecting_twice_at_once_leaves_exactly_one_connection()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Connect(client)));

        responses.Count(x => x.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(x => x.StatusCode == HttpStatusCode.Conflict).ShouldBe(5);
    }

    [Theory]
    [InlineData("{\"kind\":\"Nonsense\"}")]
    [InlineData("{\"kind\":7}")]
    [InlineData("{}")]
    public async Task An_unknown_kind_is_refused(string body)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var response = await client.PostAsync(
            "/api/connection", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Current(client)).ShouldBeNull();
    }

    [Fact]
    public async Task Capacities_are_read_through_the_connection()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        var capacities = await client.GetFromJsonAsync<List<CapacityResponse>>("/api/connection/capacities", Json, Cancel);

        capacities.ShouldNotBeNull();
        capacities.Select(x => x.Name).ShouldBe(["demo-production", "demo-uat", "demo-empty"]);
        // The demo has one capacity with nothing on it, to start a fleet from scratch on.
        capacities.Select(x => x.WorkspaceCount > 0).ShouldBe([true, true, false]);
        capacities[^1].WorkspaceCount.ShouldBe(0);
    }

    [Fact]
    public async Task Disconnecting_removes_the_connection_and_allows_a_new_one()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        (await client.DeleteAsync("/api/connection", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Current(client)).ShouldBeNull();
        (await client.DeleteAsync("/api/connection", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Connect(client)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /* ----------------------------------- Scope ----------------------------------- */

    private static Task<HttpResponseMessage> SetScope(HttpClient client, params Guid[] capacityIds) =>
        client.PutAsJsonAsync("/api/connection/scope", new { capacityIds }, Cancel);

    private static async Task<List<CapacityResponse>> Capacities(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CapacityResponse>>("/api/connection/capacities", Json, Cancel))!;

    [Fact]
    public async Task Nothing_is_in_scope_until_the_operator_chooses()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        (await Current(client))!.Scope.ShouldBeEmpty();
        (await Capacities(client)).ShouldAllBe(x => !x.InScope);
    }

    [Fact]
    public async Task Choosing_a_capacity_puts_exactly_that_one_in_scope_and_stores_only_that_one()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        (await SetScope(client, DemoFleet.Production.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Current(client))!.Scope.Select(x => (x.Id, x.Name)).ShouldBe([(DemoFleet.Production.Id, "demo-production")]);
        (await Capacities(client)).Where(x => x.InScope).Select(x => x.Name).ShouldBe(["demo-production"]);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var stored = await db.Database.SqlQueryRaw<string>("select name as \"Value\" from connection_capacity").ToListAsync(Cancel);
        stored.ShouldBe(["demo-production"], "a capacity that was not chosen is never written down");
    }

    [Fact]
    public async Task The_scope_can_be_changed_and_cleared()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        await SetScope(client, DemoFleet.Production.Id);
        (await SetScope(client, DemoFleet.Uat.Id, DemoFleet.Production.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Current(client))!.Scope.Select(x => x.Name).ShouldBe(["demo-production", "demo-uat"]);

        (await SetScope(client, DemoFleet.Uat.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Current(client))!.Scope.Select(x => x.Name).ShouldBe(["demo-uat"]);

        (await SetScope(client)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Current(client))!.Scope.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_capacity_the_connection_cannot_see_is_refused_and_nothing_changes()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);
        await SetScope(client, DemoFleet.Uat.Id);

        var response = await SetScope(client, DemoFleet.Production.Id, Guid.NewGuid());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Current(client))!.Scope.Select(x => x.Name).ShouldBe(["demo-uat"]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"capacityIds\":null}")]
    [InlineData("{\"capacityIds\":[\"not-a-guid\"]}")]
    public async Task A_malformed_scope_is_refused(string body)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);

        var response = await client.PutAsync(
            "/api/connection/scope", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Scope_needs_a_connection_and_a_signed_in_operator()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var anonymous = factory.CreateClient();
        (await SetScope(anonymous, DemoFleet.Uat.Id)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var client = await SignedInClient(factory);
        (await SetScope(client, DemoFleet.Uat.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Disconnecting_forgets_the_scope_too()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);
        await SetScope(client, DemoFleet.Production.Id);

        await client.DeleteAsync("/api/connection", Cancel);
        await Connect(client);

        (await Current(client))!.Scope.ShouldBeEmpty();
    }

    [Fact]
    public async Task When_the_capacities_cannot_be_read_the_scope_is_not_changed_and_the_reason_stays_in_the_log()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
        };
        using var client = await SignedInClient(factory);
        await Connect(client, new { kind = "AzureCli" });

        var response = await SetScope(client, Guid.NewGuid());

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        (await response.Content.ReadAsStringAsync(Cancel)).ShouldNotContain("Snapshot", Case.Insensitive, "internal details stay in the server log");
        (await Current(client))!.Scope.ShouldBeEmpty();
        (await client.GetAsync("/api/connection/capacities", Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadGateway);
    }

    /* ------------------------------ Azure CLI sign-in ------------------------------ */

    [Fact]
    public async Task Without_an_Azure_CLI_sign_in_the_option_says_so_and_connecting_is_refused()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);

        var status = await client.GetFromJsonAsync<AzureCliResponse>("/api/connection/azure-cli", Json, Cancel);
        status!.Available.ShouldBeFalse();
        status.Detail!.ShouldContain("az login");

        (await Connect(client, new { kind = "AzureCli" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Current(client)).ShouldBeNull();
    }

    [Fact]
    public async Task With_a_sign_in_the_option_names_the_account()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
        };
        using var client = await SignedInClient(factory);

        var status = await client.GetFromJsonAsync<AzureCliResponse>("/api/connection/azure-cli", Json, Cancel);

        status!.Available.ShouldBeTrue();
        status.Account.ShouldBe(FakeCredential.Account);
    }

    [Fact]
    public async Task Connecting_with_the_Azure_CLI_stores_who_and_is_honest_when_checks_fail()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
        };
        using var client = await SignedInClient(factory);

        (await Connect(client, new { kind = "AzureCli" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var connection = await Current(client);
        connection.ShouldNotBeNull();
        connection.Kind.ShouldBe(ConnectionKind.AzureCli);
        connection.Account.ShouldBe(FakeCredential.Account);
        connection.Mode.ShouldBe(ConnectionMode.ReadWrite);
        connection.Capabilities.Single(x => x.Key == Capability.SignIn).Status.ShouldBe(CapabilityStatus.Ok);
        // The test server cannot reach Microsoft, so the remaining checks fail, and the connection says so.
        connection.IsReady.ShouldBeFalse();
        connection.Capabilities.Single(x => x.Key == Capability.Capacities).Status.ShouldBe(CapabilityStatus.Failed);
    }

    [Fact]
    public async Task The_test_server_never_sends_anything_to_Microsoft()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
        };
        using var client = await SignedInClient(factory);
        await Connect(client, new { kind = "AzureCli" });

        await using var scope = factory.Services.CreateAsyncScope();
        var receipt = await scope.ServiceProvider.GetRequiredService<FleetDbContext>().MicrosoftRequests.ToListAsync(Cancel);

        receipt.ShouldNotBeEmpty("the attempts are on the receipt");
        receipt.ShouldAllBe(x => x.Outcome == RequestOutcome.Refused && x.Status == null);
        receipt.ShouldAllBe(x => x.Method == "GET");
    }

    [Fact]
    public async Task The_database_refuses_a_mode_it_does_not_know()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await SignedInClient(factory);
        await Connect(client);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        var tamper = () => db.Database.ExecuteSqlRawAsync("update connection set mode = 'Everything'", Cancel);

        (await tamper.ShouldThrowAsync<Npgsql.PostgresException>()).ConstraintName.ShouldBe("ck_connection_mode");
    }
}
