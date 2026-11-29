using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.PowerBi;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Tests.Fleet;

namespace PbiOps.Tests.Connections;

/// <summary>Connecting as a service principal or a managed identity: the ways a server signs in without a person.</summary>
[Collection(PostgresCollection.Name)]
public sealed class IdentityConnectionTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly Guid Tenant = Guid.Parse("0f0f0f0f-0000-4000-8000-000000000001");
    private static readonly Guid Client = Guid.Parse("0a0a0a0a-0000-4000-8000-000000000002");
    private const string Secret = "s3cret~Value.From-The_Portal";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Stands in for Microsoft Entra ID: it remembers who asked to sign in and says yes or no.</summary>
    private sealed class FakeIdentities(Func<string?, bool>? accepts = null) : IIdentitySignIn
    {
        public List<(Guid Tenant, Guid Client, string Secret)> ServicePrincipals { get; } = [];

        public List<Guid?> ManagedIdentities { get; } = [];

        public TokenCredential ForServicePrincipal(Guid tenantId, Guid clientId, string clientSecret)
        {
            ServicePrincipals.Add((tenantId, clientId, clientSecret));
            return new FakeCredential(works: accepts?.Invoke(clientSecret) ?? true);
        }

        public TokenCredential ForManagedIdentity(Guid? clientId)
        {
            ManagedIdentities.Add(clientId);
            return new FakeCredential(works: accepts?.Invoke(null) ?? true);
        }
    }

    private static async Task<HttpClient> SignedIn(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        return client;
    }

    private static object Typed(string? tenant = null, string? client = null, string? secret = Secret) =>
        new { kind = "ServicePrincipal", servicePrincipal = new { tenantId = tenant ?? Tenant.ToString(), clientId = client ?? Client.ToString(), clientSecret = secret } };

    private static async Task<Connection?> Stored(FleetServerFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FleetDbContext>().Connections.AsNoTracking().SingleOrDefaultAsync(Cancel);
    }

    [Fact]
    public async Task A_service_principal_typed_in_connects_and_its_secret_is_stored_encrypted_and_never_shown()
    {
        var identities = new FakeIdentities();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = identities };
        using var client = await SignedIn(factory);

        var response = await client.PostAsJsonAsync("/api/connection", Typed(tenant: $"  {Tenant} ", secret: $" {Secret} "), Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Cancel);
        body.ShouldNotContain(Secret);
        var connection = JsonSerializer.Deserialize<ConnectionResponse>(body, Json)!;
        (connection.Kind, connection.Account, connection.Mode).ShouldBe((ConnectionKind.ServicePrincipal, Client.ToString(), ConnectionMode.ReadWrite));
        connection.Capabilities.Single(x => x.Key == Capability.SignIn).Status.ShouldBe(CapabilityStatus.Ok);

        // Signed in as exactly who was typed, with the secret as typed, less the spaces around it.
        identities.ServicePrincipals.ShouldHaveSingleItem().ShouldBe((Tenant, Client, Secret));

        var stored = (await Stored(factory))!;
        (stored.TenantId, stored.ClientId).ShouldBe((Tenant, Client));
        stored.ProtectedSecret.ShouldNotBeNull();
        stored.ProtectedSecret.ShouldNotContain(Secret);
        (await client.GetStringAsync("/api/connection", Cancel)).ShouldNotContain(Secret);
        (await client.GetStringAsync("/api/connection", Cancel)).ShouldNotContain(stored.ProtectedSecret);
    }

    [Fact]
    public async Task After_a_restart_the_stored_secret_still_signs_the_service_principal_in()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using (var first = new FleetServerFactory(database) { Identities = new FakeIdentities() })
        {
            using var client = await SignedIn(first);
            (await client.PostAsJsonAsync("/api/connection", Typed(), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var identities = new FakeIdentities();
        await using var restarted = new FleetServerFactory(database) { Identities = identities };
        using var again = restarted.CreateClient();
        (await again.PostAsJsonAsync("/api/session", new SignInRequest("owner@example.com", "correct horse battery"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var check = await again.PostAsync("/api/connection/check", null, Cancel);

        check.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await check.Content.ReadFromJsonAsync<ConnectionResponse>(Json, Cancel))!.Capabilities.Single(x => x.Key == Capability.SignIn).Status.ShouldBe(CapabilityStatus.Ok);
        identities.ServicePrincipals.ShouldHaveSingleItem().ShouldBe((Tenant, Client, Secret));
    }

    [Fact]
    public async Task A_service_principal_that_cannot_sign_in_is_refused_and_nothing_is_stored()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = new FakeIdentities(secret => secret != "wrong") };
        using var client = await SignedIn(factory);

        var refused = await client.PostAsJsonAsync("/api/connection", Typed(secret: "wrong"), Cancel);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        problem.Title.ShouldBe("The service principal could not sign in.");
        problem.Detail!.ShouldNotContain("wrong");
        (await Stored(factory)).ShouldBeNull();

        // With the right secret it goes through.
        (await client.PostAsJsonAsync("/api/connection", Typed(), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task What_is_typed_wrong_is_named_field_by_field_before_anyone_is_asked_to_sign_in()
    {
        var identities = new FakeIdentities();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = identities };
        using var client = await SignedIn(factory);

        async Task<IDictionary<string, string[]>> Refused(object body)
        {
            var response = await client.PostAsJsonAsync("/api/connection", body, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused(Typed(tenant: "contoso.example", client: "PBI-Ops", secret: ""))).Keys.Order().ShouldBe(["clientId", "clientSecret", "tenantId"]);
        // The portal shows a secret's ID next to its value; pasting the ID is the usual mistake.
        (await Refused(Typed(secret: Guid.NewGuid().ToString())))["clientSecret"][0].ShouldStartWith("That looks like the secret's ID.");
        identities.ServicePrincipals.ShouldBeEmpty();
        (await Stored(factory)).ShouldBeNull();
    }

    [Fact]
    public async Task A_service_principal_in_the_servers_configuration_connects_without_anything_being_typed_or_stored()
    {
        var identities = new FakeIdentities();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            Identities = identities,
            Settings =
            {
                ["PowerBi:ServicePrincipal:TenantId"] = Tenant.ToString(),
                ["PowerBi:ServicePrincipal:ClientId"] = Client.ToString(),
                ["PowerBi:ServicePrincipal:ClientSecret"] = Secret,
            },
        };
        using var client = await SignedIn(factory);

        var methods = await client.GetStringAsync("/api/connection/methods", Cancel);
        var connected = await client.PostAsJsonAsync("/api/connection", new { kind = "ServicePrincipal" }, Cancel);

        methods.ShouldNotContain(Secret);
        JsonSerializer.Deserialize<ConnectionMethodsResponse>(methods, Json)!.ServicePrincipal.ShouldBe(new ServicePrincipalMethodResponse(true, Client, Tenant));
        connected.StatusCode.ShouldBe(HttpStatusCode.OK);
        identities.ServicePrincipals.ShouldHaveSingleItem().ShouldBe((Tenant, Client, Secret));
        var stored = (await Stored(factory))!;
        (stored.Kind, stored.ClientId, stored.ProtectedSecret).ShouldBe((ConnectionKind.ServicePrincipal, Client, null));
    }

    [Fact]
    public async Task Without_configuration_there_is_nothing_to_connect_with_until_it_is_typed_or_turned_on()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = new FakeIdentities() };
        using var client = await SignedIn(factory);

        var methods = (await client.GetFromJsonAsync<ConnectionMethodsResponse>("/api/connection/methods", Json, Cancel))!;
        var principal = await client.PostAsJsonAsync("/api/connection", new { kind = "ServicePrincipal" }, Cancel);
        var identity = await client.PostAsJsonAsync("/api/connection", new { kind = "ManagedIdentity" }, Cancel);

        (methods.ServicePrincipal.Configured, methods.ManagedIdentity.Enabled).ShouldBe((false, false));
        principal.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await principal.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("No service principal is configured on the server.");
        identity.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await identity.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("Managed identity is not turned on for this server.");
        (await Stored(factory)).ShouldBeNull();
    }

    [Fact]
    public async Task A_managed_identity_connects_where_the_server_was_told_it_has_one()
    {
        var identities = new FakeIdentities();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            Identities = identities,
            Settings = { ["PowerBi:ManagedIdentity:Enabled"] = "true", ["PowerBi:ManagedIdentity:ClientId"] = Client.ToString() },
        };
        using var client = await SignedIn(factory);

        var connected = await client.PostAsJsonAsync("/api/connection", new { kind = "ManagedIdentity" }, Cancel);

        connected.StatusCode.ShouldBe(HttpStatusCode.OK);
        var connection = (await connected.Content.ReadFromJsonAsync<ConnectionResponse>(Json, Cancel))!;
        (connection.Kind, connection.Account).ShouldBe((ConnectionKind.ManagedIdentity, Client.ToString()));
        identities.ManagedIdentities.ShouldBe([Client]);
        (await Stored(factory))!.ProtectedSecret.ShouldBeNull();
    }

    [Fact]
    public async Task A_managed_identity_that_is_not_there_is_refused_with_the_reason()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            Identities = new FakeIdentities(_ => false),
            Settings = { ["PowerBi:ManagedIdentity:Enabled"] = "true" },
        };
        using var client = await SignedIn(factory);

        var refused = await client.PostAsJsonAsync("/api/connection", new { kind = "ManagedIdentity" }, Cancel);

        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!;
        (problem.Title, problem.Detail!.StartsWith("No sign-in is available.")).ShouldBe(("The managed identity could not sign in.", true));
        (await Stored(factory)).ShouldBeNull();
    }

    [Fact]
    public async Task These_connections_can_be_changed_through_like_any_other_and_are_locked_when_their_owner_says_so()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = new FakeIdentities() };
        using var client = await SignedIn(factory);
        await client.PostAsJsonAsync("/api/connection", Typed(), Cancel);

        var open = (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;
        (open.Locked, open.LockReason, open.Limit).ShouldBe((false, null, null));

        (await client.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var plans = (await client.GetFromJsonAsync<PlanListResponse>("/api/plans", Json, Cancel))!;

        plans.Locked.ShouldBeTrue();
        plans.LockReason!.ShouldStartWith("This connection is read-only.");
        (await factory.Services.GetRequiredService<PbiOps.Core.Changes.IFleetWriterFactory>().TryCreateAsync((await Stored(factory))!, Cancel)).ShouldBeNull();
    }

    [Fact]
    public async Task An_installation_connected_with_a_persons_sign_in_can_move_to_a_service_principal_and_keeps_everything()
    {
        var identities = new FakeIdentities();
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
            Identities = identities,
        };
        using var client = await SignedIn(factory);
        (await client.PostAsJsonAsync("/api/connection", new { kind = "AzureCli", mode = "ManagedOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = (await Stored(factory))!;
        (before.Kind, before.TenantId, before.Account).ShouldBe((ConnectionKind.AzureCli, FakeCredential.TenantId, FakeCredential.Account));

        // A principal of another tenant is another estate, not another way to sign in.
        var elsewhere = await client.PutAsJsonAsync("/api/connection/sign-in", Typed(tenant: Guid.NewGuid().ToString()), Cancel);
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await elsewhere.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("That identity belongs to another tenant.");

        // What is typed is checked as when connecting, and a secret that does not work changes nothing.
        (await client.PutAsJsonAsync("/api/connection/sign-in", Typed(tenant: "nonsense"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await using (var rejecting = new FleetServerFactory(await postgres.CreateDatabaseAsync())
        {
            AzureCli = new FakeCredential(token: FakeCredential.Jwt),
            Identities = new FakeIdentities(accepts: _ => false),
        })
        {
            using var other = await SignedIn(rejecting);
            await other.PostAsJsonAsync("/api/connection", new { kind = "AzureCli" }, Cancel);
            var failed = await other.PutAsJsonAsync("/api/connection/sign-in", Typed(), Cancel);
            failed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await failed.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("That identity could not sign in.");
            (await Stored(rejecting))!.Kind.ShouldBe(ConnectionKind.AzureCli);
        }

        (await Stored(factory))!.Kind.ShouldBe(ConnectionKind.AzureCli);

        var moved = await client.PutAsJsonAsync("/api/connection/sign-in", Typed(), Cancel);
        moved.StatusCode.ShouldBe(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Cancel));
        var text = await moved.Content.ReadAsStringAsync(Cancel);
        text.ShouldNotContain(Secret);

        // The same connection, signing in another way. What its owner chose is kept; the secret is stored encrypted.
        var after = (await Stored(factory))!;
        (after.Id, after.Kind, after.TenantId, after.ClientId, after.Account, after.Mode, after.CreatedAt)
            .ShouldBe((before.Id, ConnectionKind.ServicePrincipal, FakeCredential.TenantId, Client, Client.ToString(), ConnectionMode.ManagedOnly, before.CreatedAt));
        after.ProtectedSecret.ShouldNotBeNull().ShouldNotContain(Secret);
        after.Capabilities.ShouldContain(x => x.Key == Capability.SignIn && x.Status == CapabilityStatus.Ok);

        // The same principal with a new secret: the stored one is replaced.
        (await client.PutAsJsonAsync("/api/connection/sign-in", Typed(secret: "a-newer-secret-value"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        identities.ServicePrincipals[^1].ShouldBe((FakeCredential.TenantId, Client, "a-newer-secret-value"));
        (await Stored(factory))!.ProtectedSecret.ShouldNotBe(after.ProtectedSecret);

        // And back to the person's sign-in: no secret is kept.
        (await client.PutAsJsonAsync("/api/connection/sign-in", new { kind = "AzureCli" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var back = (await Stored(factory))!;
        (back.Kind, back.ClientId, back.ProtectedSecret, back.Account).ShouldBe((ConnectionKind.AzureCli, null, null, FakeCredential.Account));
    }

    [Fact]
    public async Task The_demo_fleet_cannot_become_a_real_tenant_by_changing_how_to_sign_in_and_only_an_owner_may_ask()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { Identities = new FakeIdentities() };
        using var client = await SignedIn(factory);

        (await client.PutAsJsonAsync("/api/connection/sign-in", Typed(), Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel);
        var refused = await client.PutAsJsonAsync("/api/connection/sign-in", Typed(), Cancel);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("The demo fleet and a real tenant are different estates.");
        (await client.PutAsJsonAsync("/api/connection/mode", new { mode = "ReadOnly" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Stored(factory))!.Kind.ShouldBe(ConnectionKind.Simulator);

        using var stranger = factory.CreateClient();
        (await stranger.PutAsJsonAsync("/api/connection/sign-in", Typed(), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_methods_endpoint_needs_a_signed_in_operator()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetAsync("/api/connection/methods", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
