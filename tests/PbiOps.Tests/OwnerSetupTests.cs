using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Data;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;

namespace PbiOps.Tests;

[Collection(PostgresCollection.Name)]
public sealed class OwnerSetupTests(PostgresFixture postgres)
{
    private const string Email = "owner@example.com";
    private const string Password = "correct horse battery";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> CreateOwner(
        HttpClient client, string? code = FleetServerFactory.SetupCode, string? email = Email, string? password = Password) =>
        client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(code, email, password), Cancel);

    private static async Task<SessionResponse> GetSession(HttpClient client) =>
        (await client.GetFromJsonAsync<SessionResponse>("/api/session", Cancel))!;

    [Fact]
    public async Task A_fresh_installation_asks_for_setup_and_has_nobody_signed_in()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var session = await GetSession(client);

        session.SetupRequired.ShouldBeTrue();
        session.Operator.ShouldBeNull();
    }

    [Fact]
    public async Task Protected_endpoints_answer_401_without_a_session()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/installation", Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.Location.ShouldBeNull("an API must not redirect to a login page");
    }

    [Fact]
    public async Task Creating_the_owner_signs_them_in_and_closes_setup()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await CreateOwner(client, email: "  Owner@Example.COM ");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var session = await GetSession(client);
        session.SetupRequired.ShouldBeFalse();
        session.Operator.ShouldNotBeNull();
        session.Operator.Email.ShouldBe("owner@example.com");
        session.Operator.Role.ShouldBe("Owner");

        var installation = await client.GetFromJsonAsync<InstallationResponse>("/api/installation", Cancel);
        installation!.OwnerClaimedAt.ShouldNotBeNull();
        installation.SetupCompletedAt.ShouldBeNull();
    }

    [Fact]
    public async Task The_session_cookie_is_http_only_and_same_site_strict()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient(new() { HandleCookies = false });

        var response = await CreateOwner(client);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("pbiops_session="));
        cookie.ShouldContain("httponly", Case.Insensitive);
        cookie.ShouldContain("samesite=strict", Case.Insensitive);
    }

    [Theory]
    [InlineData("WRONG-CODE", Email, Password, "setupCode")]
    [InlineData(null, Email, Password, "setupCode")]
    [InlineData(FleetServerFactory.SetupCode, "not-an-email", Password, "email")]
    [InlineData(FleetServerFactory.SetupCode, "two@@example.com", Password, "email")]
    [InlineData(FleetServerFactory.SetupCode, Email, "too short", "password")]
    [InlineData(FleetServerFactory.SetupCode, Email, null, "password")]
    public async Task Bad_input_is_refused_and_names_the_field(string? code, string? email, string? password, string field)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await CreateOwner(client, code, email, password);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Cancel);
        problem!.Errors.Keys.ShouldBe([field]);
        (await GetSession(client)).SetupRequired.ShouldBeTrue("a refused attempt must not close setup");
    }

    [Theory]
    [InlineData("test-code")]
    [InlineData("TESTCODE")]
    [InlineData(" test code ")]
    public async Task The_setup_code_ignores_case_dashes_and_spaces(string typed)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        (await CreateOwner(client, code: typed)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Setup_works_only_once()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();

        (await CreateOwner(first)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = await CreateOwner(second, email: "intruder@example.com");

        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await GetSession(second)).Operator.ShouldBeNull();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        (await db.Operators.Select(x => x.Email).ToListAsync(Cancel)).ShouldBe([Email]);
    }

    [Fact]
    public async Task Two_people_submitting_at_once_produce_exactly_one_owner()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var clients = Enumerable.Range(0, 8).Select(_ => factory.CreateClient()).ToList();

        var responses = await Task.WhenAll(clients.Select((c, i) => CreateOwner(c, email: $"racer{i}@example.com")));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        (await db.Operators.CountAsync(Cancel)).ShouldBe(1);
    }

    [Fact]
    public async Task The_password_is_stored_as_a_hash()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await CreateOwner(client);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var owner = await db.Operators.SingleAsync(Cancel);

        owner.PasswordHash.ShouldNotBeNullOrWhiteSpace();
        owner.PasswordHash.ShouldNotContain(Password);
    }

    [Fact]
    public async Task Signing_out_and_back_in_works()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();
        await CreateOwner(client);

        (await client.DeleteAsync("/api/session", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetSession(client)).Operator.ShouldBeNull();
        (await client.GetAsync("/api/installation", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var signIn = await client.PostAsJsonAsync("/api/session", new SignInRequest("OWNER@example.com", Password), Cancel);

        signIn.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetSession(client)).Operator!.Email.ShouldBe(Email);
    }

    [Theory]
    [InlineData(Email, "the wrong password")]
    [InlineData("nobody@example.com", Password)]
    [InlineData(null, null)]
    public async Task Wrong_credentials_get_the_same_401(string? email, string? password)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var owner = factory.CreateClient();
        await CreateOwner(owner);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/session", new SignInRequest(email, password), Cancel);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await response.Content.ReadAsStringAsync(Cancel)).ShouldBeEmpty("the answer must not say which part was wrong");
        (await GetSession(client)).Operator.ShouldBeNull();
    }

    [Fact]
    public async Task Guessing_is_slowed_down()
    {
        await using var factory = new FleetServerFactory(await postgres.CreateDatabaseAsync()) { AttemptsPerMinute = 3 };
        using var client = factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            statuses.Add((await CreateOwner(client, code: $"GUESS-{attempt}")).StatusCode);
        }

        statuses.ShouldBe([
            HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest,
            HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests,
        ]);
        (await CreateOwner(client)).StatusCode.ShouldBe(
            HttpStatusCode.TooManyRequests, "the right code must not get through once the limit is hit");
    }

    [Fact]
    public async Task A_session_survives_a_server_restart()
    {
        var database = await postgres.CreateDatabaseAsync();
        string cookie;

        await using (var first = new FleetServerFactory(database))
        {
            using var client = first.CreateClient(new() { HandleCookies = false });
            var created = await CreateOwner(client);
            cookie = created.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("pbiops_session=")).Split(';')[0];
        }

        await using var second = new FleetServerFactory(database);
        using var later = second.CreateClient(new() { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/session");
        request.Headers.Add("Cookie", cookie);

        var session = await (await later.SendAsync(request, Cancel)).Content.ReadFromJsonAsync<SessionResponse>(Cancel);

        session!.Operator!.Email.ShouldBe(Email);
    }
}
