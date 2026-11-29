using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Operators;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;

namespace PbiOps.Tests;

[Collection(PostgresCollection.Name)]
public sealed class TeamAndRolesTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private const string OwnerEmail = "owner@example.com";
    private const string Password = "correct horse battery";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> Owner(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, OwnerEmail, Password), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return client;
    }

    private static async Task<TeamMemberResponse> Add(HttpClient owner, string email, string role, string? password = "a first long password")
    {
        var response = await owner.PostAsJsonAsync("/api/operators", new { email, role, password }, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<TeamMemberResponse>(Json, Cancel))!;
    }

    private static async Task<HttpClient> SignedInAs(FleetServerFactory factory, string email, string password = "a first long password")
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/session", new SignInRequest(email, password), Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return client;
    }

    private static HttpRequestMessage Request(string method, string path) => new(new HttpMethod(method), path)
    {
        Content = method == "GET" || method == "DELETE" ? null : JsonContent.Create(new { }),
    };

    public static TheoryData<string, string> Changes => new()
    {
        { "POST", "/api/sync" },
        { "PUT", "/api/customers/rule" },
        { "PUT", "/api/catalog/decision" },
        { "PUT", "/api/findings/dismissal" },
        { "PUT", "/api/fleet/binding" },
        { "POST", "/api/plans" },
        { "POST", "/api/plans/0198a000-0000-7000-8000-000000000000/apply" },
        { "POST", "/api/plans/0198a000-0000-7000-8000-000000000000/cancel" },
        { "DELETE", "/api/plans/0198a000-0000-7000-8000-000000000000" },
        { "POST", "/api/releases?fileName=a.rdl" },
        { "DELETE", "/api/releases/0198a000-0000-7000-8000-000000000000" },
        { "POST", "/api/connection/check" },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_viewer_can_change_nothing_and_an_operator_can(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await Add(owner, "viewer@example.com", "Viewer");
        await Add(owner, "operator@example.com", "Operator");
        using var viewer = await SignedInAs(factory, "viewer@example.com");
        using var op = await SignedInAs(factory, "operator@example.com");

        var refused = await viewer.SendAsync(Request(method, path), Cancel);
        var allowed = await op.SendAsync(Request(method, path), Cancel);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("Your role cannot change anything.");
        // Whatever the operator is answered, it is not "you may not": the request got as far as being looked at.
        allowed.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
        allowed.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_viewer_can_read_everything_end_their_session_and_change_their_own_password()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await Add(owner, "viewer@example.com", "Viewer");
        using var viewer = await SignedInAs(factory, "viewer@example.com");

        foreach (var path in new[] { "/api/status", "/api/connection", "/api/customers", "/api/findings", "/api/catalog", "/api/plans", "/api/releases", "/api/audit", "/api/requests" })
        {
            (await viewer.GetAsync(path, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK, path);
        }

        (await viewer.GetFromJsonAsync<SessionResponse>("/api/session", Json, Cancel))!.Operator!.Role.ShouldBe("Viewer");
        // Trying a naming rule out stores nothing, so it is open; with nothing connected it answers "not found", not "forbidden".
        (await viewer.PostAsJsonAsync("/api/customers/preview", new NamingRuleDto([]), Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await viewer.PutAsJsonAsync("/api/session/password", new ChangePasswordRequest("a first long password", "another long password"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await viewer.DeleteAsync("/api/session", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var again = await SignedInAs(factory, "viewer@example.com", "another long password");
    }

    [Theory]
    [InlineData("GET", "/api/operators")]
    [InlineData("POST", "/api/operators")]
    [InlineData("PUT", "/api/operators/0198a000-0000-7000-8000-000000000000/role")]
    [InlineData("DELETE", "/api/operators/0198a000-0000-7000-8000-000000000000")]
    [InlineData("POST", "/api/connection")]
    [InlineData("DELETE", "/api/connection")]
    [InlineData("PUT", "/api/connection/scope")]
    public async Task Who_may_sign_in_and_what_is_connected_are_for_owners_alone(string method, string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await Add(owner, "operator@example.com", "Operator");
        using var op = await SignedInAs(factory, "operator@example.com");
        using var stranger = factory.CreateClient();

        (await op.SendAsync(Request(method, path), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await stranger.SendAsync(Request(method, path), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await owner.SendAsync(Request(method, path), Cancel)).StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_team_lists_everyone_and_marks_the_one_asking()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var added = await Add(owner, "  Second@Example.com ", "Operator");

        var team = (await owner.GetFromJsonAsync<TeamResponse>("/api/operators", Json, Cancel))!;

        (added.Email, added.Role, added.HasPassword, added.IsYou, added.LastSignedInAt).ShouldBe(("second@example.com", OperatorRole.Operator, true, false, null));
        team.Members.Select(x => (x.Email, x.Role, x.IsYou)).ShouldBe([(OwnerEmail, OperatorRole.Owner, true), ("second@example.com", OperatorRole.Operator, false)]);
        (team.SsoEnabled, team.SsoAddsNewcomersAs).ShouldBe((false, null));
        (await owner.GetStringAsync("/api/operators", Cancel)).ShouldNotContain("PasswordHash", Case.Insensitive);
    }

    [Fact]
    public async Task Adding_someone_is_refused_when_it_could_not_work()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);

        async Task<IDictionary<string, string[]>> Refused(object body)
        {
            var response = await owner.PostAsJsonAsync("/api/operators", body, Cancel);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors;
        }

        (await Refused(new { email = "not an address", role = "Viewer", password = "a first long password" })).Keys.ShouldBe(["email"]);
        (await Refused(new { email = "a@example.com", password = "a first long password" })).Keys.ShouldBe(["role"]);
        (await Refused(new { email = "a@example.com", role = "Viewer", password = "short" }))["password"].ShouldBe(["Use at least 12 characters."]);
        // Without single sign-on, someone with no password could never get in.
        (await Refused(new { email = "a@example.com", role = "Viewer" }))["password"][0].ShouldStartWith("Give a first password.");
        (await owner.PostAsJsonAsync("/api/operators", new { email = OwnerEmail.ToUpperInvariant(), role = "Viewer", password = "a first long password" }, Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_change_of_role_takes_effect_at_once_and_removal_ends_the_session()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var member = await Add(owner, "operator@example.com", "Operator");
        using var op = await SignedInAs(factory, "operator@example.com");
        (await op.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await owner.PutAsJsonAsync($"/api/operators/{member.Id}/role", new { role = "Viewer" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The same session, no new sign-in: the next request already has the new role.
        (await op.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await op.GetFromJsonAsync<SessionResponse>("/api/session", Json, Cancel))!.Operator!.Role.ShouldBe("Viewer");

        (await owner.DeleteAsync($"/api/operators/{member.Id}", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await op.GetAsync("/api/customers", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await op.GetFromJsonAsync<SessionResponse>("/api/session", Json, Cancel))!.Operator.ShouldBeNull();
        (await factory.CreateClient().PostAsJsonAsync("/api/session", new SignInRequest("operator@example.com", "a first long password"), Cancel))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_installation_is_never_left_without_an_owner()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        var me = (await owner.GetFromJsonAsync<TeamResponse>("/api/operators", Json, Cancel))!.Members.Single();

        var demote = await owner.PutAsJsonAsync($"/api/operators/{me.Id}/role", new { role = "Operator" }, Cancel);
        var remove = await owner.DeleteAsync($"/api/operators/{me.Id}", Cancel);

        demote.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await demote.Content.ReadFromJsonAsync<ProblemDetails>(Json, Cancel))!.Title.ShouldBe("This is the only owner.");
        remove.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // With a second owner, the first may step down.
        var second = await Add(owner, "second@example.com", "Owner");
        (await owner.PutAsJsonAsync($"/api/operators/{me.Id}/role", new { role = "Operator" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetAsync("/api/operators", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var other = await SignedInAs(factory, "second@example.com");
        (await other.PutAsJsonAsync($"/api/operators/{second.Id}/role", new { role = "Viewer" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await other.PutAsJsonAsync($"/api/operators/{Guid.NewGuid()}/role", new { role = "Viewer" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_password_is_changed_only_by_someone_who_knows_the_current_one()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);

        var wrong = await owner.PutAsJsonAsync("/api/session/password", new ChangePasswordRequest("not it at all, sorry", "a brand new passphrase"), Cancel);
        var weak = await owner.PutAsJsonAsync("/api/session/password", new ChangePasswordRequest(Password, "short"), Cancel);
        var changed = await owner.PutAsJsonAsync("/api/session/password", new ChangePasswordRequest(Password, "a brand new passphrase"), Cancel);

        (await wrong.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors["currentPassword"].ShouldBe(["That is not your current password."]);
        (await weak.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json, Cancel))!.Errors.Keys.ShouldBe(["newPassword"]);
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await factory.CreateClient().PostAsJsonAsync("/api/session", new SignInRequest(OwnerEmail, Password), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var again = await SignedInAs(factory, OwnerEmail, "a brand new passphrase");
        (await factory.CreateClient().PutAsJsonAsync("/api/session/password", new ChangePasswordRequest("x", "a brand new passphrase"), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /* ---------------------------- Single sign-on ---------------------------- */

    private static FleetServerFactory WithSso(string database, string? autoProvision = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["Auth:Oidc:Authority"] = "https://login.example.test/tenant",
            ["Auth:Oidc:ClientId"] = "pbi-ops",
            ["Auth:Oidc:DisplayName"] = "Example Corp",
        };
        if (autoProvision is not null) settings["Auth:Oidc:AutoProvision"] = autoProvision;
        return new FleetServerFactory(database) { Settings = settings };
    }

    private static ClaimsPrincipal Provider(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(x => new Claim(x.Type, x.Value)), "oidc"));

    private static async Task<Operator?> Resolve(FleetServerFactory factory, ClaimsPrincipal external)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SsoSignIn>().ResolveAsync(external, Cancel);
    }

    [Fact]
    public async Task Without_a_provider_configured_single_sign_on_is_not_offered()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await client.GetFromJsonAsync<SessionResponse>("/api/session", Json, Cancel))!.Sso.ShouldBe(new SsoResponse(false, "single sign-on"));
        (await client.GetAsync("/api/session/sso", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Single_sign_on_lets_in_the_people_an_owner_added_and_nobody_else()
    {
        await using var factory = WithSso(await postgres.CreateDatabaseAsync());
        using var owner = await Owner(factory);
        // With single sign-on set up, someone can be added without a password.
        var added = await Add(owner, "colleague@example.com", "Operator", password: null);

        var known = await Resolve(factory, Provider(("email", "Colleague@Example.com"), ("email_verified", "true")));
        var byName = await Resolve(factory, Provider(("preferred_username", "colleague@example.com")));
        var stranger = await Resolve(factory, Provider(("email", "stranger@example.com")));
        var unverified = await Resolve(factory, Provider(("email", "colleague@example.com"), ("email_verified", "false")));
        var nameless = await Resolve(factory, Provider(("sub", "abc123"), ("name", "Some One")));

        (known!.Id, known.Role, known.LastSignedInAt.HasValue).ShouldBe((added.Id, OperatorRole.Operator, true));
        byName!.Id.ShouldBe(added.Id);
        (stranger, unverified, nameless).ShouldBe((null, null, null));

        (await factory.CreateClient().GetFromJsonAsync<SessionResponse>("/api/session", Json, Cancel))!.Sso.ShouldBe(new SsoResponse(true, "Example Corp"));
        (added.HasPassword, (await owner.GetFromJsonAsync<TeamResponse>("/api/operators", Json, Cancel))!.SsoEnabled).ShouldBe((false, true));
        // No password opens an account that has none.
        foreach (var password in new[] { "", "a first long password" })
        {
            (await factory.CreateClient().PostAsJsonAsync("/api/session", new SignInRequest("colleague@example.com", password), Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task Newcomers_can_be_let_in_with_a_modest_role_and_never_as_owners()
    {
        await using var viewers = WithSso(await postgres.CreateDatabaseAsync(), "Viewer");
        using var owner = await Owner(viewers);

        var newcomer = await Resolve(viewers, Provider(("email", "new@example.com")));

        (newcomer!.Role, newcomer.HasPassword).ShouldBe((OperatorRole.Viewer, false));
        (await owner.GetFromJsonAsync<TeamResponse>("/api/operators", Json, Cancel))!.SsoAddsNewcomersAs.ShouldBe(OperatorRole.Viewer);

        // Asking for newcomers to become owners is ignored: that role is only ever given by an owner.
        await using var owners = WithSso(await postgres.CreateDatabaseAsync(), "Owner");
        using var first = await Owner(owners);
        (await Resolve(owners, Provider(("email", "new@example.com")))).ShouldBeNull();
    }

    [Fact]
    public async Task Single_sign_on_cannot_claim_an_installation_that_has_no_owner_yet()
    {
        await using var factory = WithSso(await postgres.CreateDatabaseAsync(), "Operator");
        // Start the server, so the database exists, and create nobody.
        (await factory.CreateClient().GetAsync("/api/status", Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await Resolve(factory, Provider(("email", "first@example.com")))).ShouldBeNull();
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<FleetDbContext>().Operators.CountAsync(Cancel)).ShouldBe(0);
    }

    /* ------------------------------ The audit log ------------------------------ */

    [Fact]
    public async Task Everything_that_is_not_a_read_is_in_the_audit_log_with_who_asked_and_how_it_was_answered()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = await Owner(factory);
        await Add(owner, "viewer@example.com", "Viewer");
        using var viewer = await SignedInAs(factory, "viewer@example.com");
        await viewer.PostAsync("/api/sync", null, Cancel);
        await owner.GetAsync("/api/customers", Cancel);
        await factory.CreateClient().PostAsJsonAsync("/api/session", new SignInRequest("Intruder@Example.com", "guess-number-one"), Cancel);

        var audit = (await owner.GetFromJsonAsync<AuditResponse>("/api/audit", Json, Cancel))!;

        // Newest first. The read is not there; the refusals are.
        audit.Events.Select(x => (x.Actor, x.Action, x.Method, x.Path, x.Status, x.Succeeded)).ShouldBe(
        [
            ("intruder@example.com", "SignIn", "POST", "/api/session", 401, false),
            ("viewer@example.com", "StartImport", "POST", "/api/sync", 403, false),
            ("viewer@example.com", "SignIn", "POST", "/api/session", 200, true),
            (OwnerEmail, "AddOperator", "POST", "/api/operators", 201, true),
            ("anonymous", "CreateOwner", "POST", "/api/setup/owner", 200, true),
        ]);
        audit.Total.ShouldBe(5);
        audit.Events[3].Summary.ShouldBe("Lets another person sign in, with a role.");
        audit.Actors.ShouldBe(["anonymous", "intruder@example.com", OwnerEmail, "viewer@example.com"]);

        // No body is ever kept, so no password is.
        var raw = await owner.GetStringAsync("/api/audit", Cancel);
        foreach (var secret in new[] { Password, "guess-number-one", "a first long password", FleetServerFactory.SetupCode })
        {
            raw.ShouldNotContain(secret);
        }

        (await owner.GetFromJsonAsync<AuditResponse>("/api/audit?failed=true", Json, Cancel))!.Events.Select(x => x.Status).ShouldBe([401, 403]);
        (await owner.GetFromJsonAsync<AuditResponse>("/api/audit?actor=viewer@example.com", Json, Cancel))!.Total.ShouldBe(2);
        (await factory.CreateClient().GetAsync("/api/audit", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
