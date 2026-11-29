using System.Net;
using System.Net.Http.Json;
using PbiOps.Server.Api;

namespace PbiOps.Tests;

[Collection(PostgresCollection.Name)]
public sealed class StatusEndpointTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Status_reports_a_healthy_fresh_installation()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var status = await client.GetFromJsonAsync<StatusResponse>(
            "/api/status", TestContext.Current.CancellationToken);

        status.ShouldNotBeNull();
        status.Name.ShouldBe("PBI-Ops");
        status.Version.ShouldBe("1.0.0");
        status.Database.ShouldBe("ok");
        status.SetupCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task The_OpenAPI_document_describes_the_status_endpoint()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var document = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        document.ShouldContain("/api/status");
        document.ShouldContain("GetStatus");
    }

    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/api/status/extra")]
    [InlineData("/openapi/v9.json")]
    public async Task Unknown_api_routes_return_404_instead_of_the_admin_ui(string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/styleguide")]
    [InlineData("/customers/some-customer")]
    public async Task Other_paths_open_the_admin_ui(string path)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .ShouldContain(FleetServerFactory.AdminUiMarker);
    }
}
