using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Estate;
using PbiOps.Server.Api;
using PbiOps.Server.Auth;
using PbiOps.Simulator;
using PbiOps.Writes;

namespace PbiOps.Tests.Changes;

/// <summary>
/// How connections are made for a customer, written down by the operator: the
/// way to have connections from the first customer on, where there is no fleet
/// to learn it from. And the gateways put in scope by hand to make them on.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ConnectionTemplateTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly byte[] Rdl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Report><Body /></Report>");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ConnectionTemplate Declared(string pattern, string type, string path, string? privacy = "Organizational") =>
        new(pattern, type, Facts.Gateway.Id, "Basic", path, 0, 0, privacy, Declared: true);

    /// <summary>No customer yet: a naming rule, the standard reports with a release each, and what the operator wrote down.</summary>
    private static PlanningFacts Empty(params ConnectionTemplate[] declared) => Facts.Build([]) with
    {
        Standard = [Facts.Dashboard, Facts.DashboardModel, Facts.Statement],
        Releases = Facts.Released(Facts.Dashboard, Facts.Statement),
        DeclaredTemplates = declared,
    };

    private static PlanDraft Onboard(PlanningFacts facts, string name = "Newco") =>
        OnboardingPlanner.Plan(facts, new OnboardRequest(name, null, null, null)).Draft.ShouldNotBeNull();

    /* ------------------------------ The planner ------------------------------ */

    [Fact]
    public void A_first_customer_gets_the_connection_that_was_written_down_and_everything_reads_through_the_only_one()
    {
        var plan = Onboard(Empty(Declared("-Pg", "PostgreSql", "db.example.test;{customer:lower}_prod")));
        var operations = plan.Steps.Select(x => x.Operation).ToList();

        operations.OfType<CreateConnection>().ShouldHaveSingleItem().ShouldBe(new CreateConnection(
            "ACME-PROD-Newco-Pg", "PostgreSql", Facts.Gateway.Id, "test-gateway", "db.example.test;newco_prod", "Basic", "Organizational"));

        // One way of making connections and no other: the model and the paginated report both read through it.
        operations.OfType<BindToConnection>().Select(x => (x.ItemName, x.Kind, x.ConnectionName)).ShouldBe([
            (Facts.Statement.Name, CatalogKind.PaginatedReport, "ACME-PROD-Newco-Pg"),
            (Facts.Dashboard.Name, CatalogKind.SemanticModel, "ACME-PROD-Newco-Pg"),
        ], ignoreOrder: true);
        plan.Notes.ShouldNotContain(x => x.Contains("No connection is created") || x.Contains("without being pointed"));
    }

    [Fact]
    public void With_two_ways_written_down_the_connections_are_made_and_the_operator_rules_which_reports_read_through_which()
    {
        var facts = Empty(
            Declared("-Pg", "PostgreSql", "db.example.test;{customer:lower}"),
            Declared("-Odbc", "Odbc", "dsn=Reporting;database={customer:lower}", privacy: null));

        var undecided = Onboard(facts);
        undecided.Steps.Select(x => x.Operation).OfType<CreateConnection>().Select(x => (x.ConnectionName, x.Path, x.PrivacyLevel)).ShouldBe([
            ("ACME-PROD-Newco-Odbc", "dsn=Reporting;database=newco", null),
            ("ACME-PROD-Newco-Pg", "db.example.test;newco", "Organizational"),
        ]);
        // Nothing says which is for what, so nothing is guessed, and the plan says so.
        undecided.Steps.Select(x => x.Operation).OfType<BindToConnection>().ShouldBeEmpty();
        undecided.Notes.ShouldContain(x => x.StartsWith("2 reports are published without being pointed at a connection"));

        var ruled = Onboard(facts with { Binding = new BindingRule("-Pg", "-Odbc") });
        ruled.Steps.Select(x => x.Operation).OfType<BindToConnection>().Select(x => (x.Kind, x.ConnectionName)).ShouldBe([
            (CatalogKind.PaginatedReport, "ACME-PROD-Newco-Odbc"),
            (CatalogKind.SemanticModel, "ACME-PROD-Newco-Pg"),
        ], ignoreOrder: true);
    }

    [Fact]
    public void Where_the_fleet_and_the_operator_speak_of_the_same_ending_the_operators_word_counts_and_the_rest_is_still_learned()
    {
        var learned = Facts.Build(["Alder", "Birch", "Cedar"]);
        ConnectionTemplates.For(learned).ShouldBe(ConnectionTemplates.Infer(learned));

        var facts = learned with { DeclaredTemplates = [Declared("-warehouse", "PostgreSql", "new-db.example.test;{customer:lower}")] };
        var templates = ConnectionTemplates.For(facts);

        templates.Select(x => (x.NamePattern, x.Declared)).ShouldBe([("-warehouse", true), ("-Reports", false)]);
        // What the fleet shows about it is kept: how many customers have one, and that models read through it.
        var postgres = templates[0];
        (postgres.PathTemplate, postgres.Customers, postgres.ModelsUse, postgres.PrivacyLevel).ShouldBe(("new-db.example.test;{customer:lower}", 3, 3, "Organizational"));
        BindingChoice.Resolve(templates, null).Models.ShouldBe(postgres);

        Onboard(facts with { Releases = Facts.Released(Facts.Dashboard, Facts.Statement) }).Steps.Select(x => x.Operation).OfType<CreateConnection>()
            .Single(x => x.Type == "PostgreSql").Path.ShouldBe("new-db.example.test;newco");
    }

    [Theory]
    [InlineData("PostgreSql", "db.example.test;{customer:lower}", null)]
    [InlineData("Sql", "db.example.test;<database>", null)]
    [InlineData("Odbc", "dsn=Reporting;database={customer}", null)]
    [InlineData("PostgreSql", "", "Say where the connection points.")]
    [InlineData("PostgreSql", "db.example.test", "Give a server and a database")]
    [InlineData("MySql", "server=db;database=x", "Give a server and a database")]
    [InlineData("PostgreSql", "a;b;c", "Give a server and a database")]
    [InlineData("Odbc", "Reporting", "An ODBC connection points at a connection string")]
    public void Where_a_connection_points_must_have_the_shape_its_type_needs(string type, string path, string? problem)
    {
        var said = DeclaredTemplate.PathProblem(type, path);
        if (problem is null) said.ShouldBeNull();
        else said.ShouldNotBeNull().ShouldStartWith(problem);
    }

    [Fact]
    public void A_new_connection_is_given_the_privacy_level_the_plan_asks_for_and_power_bis_own_when_it_asks_for_none()
    {
        static CreateConnection With(string? privacy) => new("c", "PostgreSql", Guid.NewGuid(), "g", "s;d", "Basic", privacy);

        PowerBiFleetWriter.PrivacyOf(With(null)).ShouldBe(Microsoft.PowerBI.Api.Models.PrivacyLevel.None);
        PowerBiFleetWriter.PrivacyOf(With("None")).ShouldBe(Microsoft.PowerBI.Api.Models.PrivacyLevel.None);
        PowerBiFleetWriter.PrivacyOf(With("organizational")).ShouldBe(Microsoft.PowerBI.Api.Models.PrivacyLevel.Organizational);
        PowerBiFleetWriter.PrivacyOf(With("Private")).ShouldBe(Microsoft.PowerBI.Api.Models.PrivacyLevel.Private);
        PowerBiFleetWriter.PrivacyOf(With("Public")).ShouldBe(Microsoft.PowerBI.Api.Models.PrivacyLevel.Public);
        Should.Throw<ChangeFailedException>(() => PowerBiFleetWriter.PrivacyOf(With("Secret"))).Message.ShouldContain("a privacy level Power BI does not know");

        // A plan written before privacy levels existed reads back as asking for none.
        var old = JsonSerializer.Deserialize<FleetOperation>(
            """{"op":"create-connection","connectionName":"c","type":"PostgreSql","gatewayId":null,"gatewayName":null,"path":"s;d","credentialType":"Basic"}""", Json);
        old.ShouldBeOfType<CreateConnection>().PrivacyLevel.ShouldBeNull();
    }

    /* -------------------------------- The API -------------------------------- */

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Cancel))!;
    }

    private static async Task WaitForImport(HttpClient client, Func<LatestSyncResponse, bool>? until = null)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var latest = (await client.GetFromJsonAsync<LatestSyncResponse>("/api/sync/latest", Json, Cancel))!;
            if (latest.Run is { Status: not SyncStatus.Running } && (until is null || until(latest))) return;
            await Task.Delay(100, Cancel);
        }

        throw new TimeoutException("The import did not finish.");
    }

    /// <summary>The demo's empty capacity in scope and imported, a naming rule, and one standard report with a release.</summary>
    private static async Task<HttpClient> EmptyEstate(FleetServerFactory factory)
    {
        var client = factory.CreateClient();
        await client.PostAsJsonAsync("/api/setup/owner", new CreateOwnerRequest(FleetServerFactory.SetupCode, "owner@example.com", "correct horse battery"), Cancel);
        (await client.PostAsJsonAsync("/api/connection", new { kind = "Simulator" }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync("/api/connection/scope", new { capacityIds = new[] { DemoFleet.Empty.Id } }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync("/api/sync", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await WaitForImport(client);
        await client.PutAsJsonAsync("/api/customers/rule", new NamingRuleDto([new NamingPrefixDto("ACME-PROD-", "PROD")]), Cancel);

        var body = new ByteArrayContent(Rdl) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };
        (await client.PostAsync("/api/releases?fileName=Monthly-Statement.rdl", body, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await client.PutAsJsonAsync("/api/catalog/decision", new { name = "Monthly-Statement", kind = "PaginatedReport", isStandard = true }, Cancel)).IsSuccessStatusCode.ShouldBeTrue();
        return client;
    }

    [Fact]
    public async Task A_gateway_nothing_uses_yet_is_put_in_scope_by_hand_and_only_one_the_connection_can_see()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await EmptyEstate(factory);

        // Nothing in scope reads through a gateway, so none is in scope, and none is stored.
        var before = await Read<List<GatewayChoiceResponse>>(await client.GetAsync("/api/connection/gateways", Cancel));
        before.Select(x => x.Name).ShouldBe(DemoFleet.Gateways.Select(x => x.Name).Order(StringComparer.OrdinalIgnoreCase));
        before.ShouldAllBe(x => !x.Chosen && !x.InUse && x.CanCreate);
        (await Read<ConnectionTemplatesResponse>(await client.GetAsync("/api/fleet/connection-templates", Cancel))).Gateways.ShouldBeEmpty();

        (await client.PutAsJsonAsync("/api/connection/gateways", new { }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var unseen = await client.PutAsJsonAsync("/api/connection/gateways", new { gatewayIds = new[] { Guid.NewGuid() } }, Cancel);
        (await Read<ValidationProblemDetails>(unseen, HttpStatusCode.BadRequest)).Errors["gatewayIds"].ShouldBe(["This connection cannot see one of those gateways."]);

        var chosen = await Read<List<GatewayChoiceResponse>>(
            await client.PutAsJsonAsync("/api/connection/gateways", new { gatewayIds = new[] { DemoFleet.UatGateway.Id } }, Cancel));
        chosen.Where(x => x.Chosen).Select(x => x.Id).ShouldBe([DemoFleet.UatGateway.Id]);

        // It can be named by a template at once, before any import has seen it.
        var templates = await Read<ConnectionTemplatesResponse>(await client.GetAsync("/api/fleet/connection-templates", Cancel));
        templates.Gateways.ShouldHaveSingleItem().ShouldBe(new TemplateGatewayResponse(DemoFleet.UatGateway.Id, DemoFleet.UatGateway.Name, "OnPremises", true));
        (templates.Templates.Count, templates.ExampleWorkspace).ShouldBe((0, "ACME-PROD-Contoso"));
        templates.Types.ShouldBe(["PostgreSql", "Sql", "MySql", "Odbc"]);

        // Choosing is the owner's, and asking who can be chosen needs a signed-in operator.
        using var stranger = factory.CreateClient();
        (await stranger.GetAsync("/api/connection/gateways", Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.PutAsJsonAsync("/api/connection/gateways", new { gatewayIds = Array.Empty<Guid>() }, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Taking it out again leaves nothing in scope.
        (await Read<List<GatewayChoiceResponse>>(await client.PutAsJsonAsync("/api/connection/gateways", new { gatewayIds = Array.Empty<Guid>() }, Cancel)))
            .ShouldAllBe(x => !x.Chosen);
    }

    [Fact]
    public async Task What_is_written_down_is_checked_and_the_first_customer_is_onboarded_with_its_connection_which_the_next_import_finds()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        using var client = await EmptyEstate(factory);
        await client.PutAsJsonAsync("/api/connection/gateways", new { gatewayIds = new[] { DemoFleet.UatGateway.Id } }, Cancel);

        object Template(object? gatewayId = null, string type = "PostgreSql", string path = "db.example.test;{customer:lower}_prod", string pattern = "-Pg", string? privacy = "Organizational") =>
            new { namePattern = pattern, type, gatewayId = gatewayId ?? DemoFleet.UatGateway.Id, pathTemplate = path, privacyLevel = privacy };

        // Each part is checked, and what is wrong is said at the field.
        var wrong = await Read<ValidationProblemDetails>(await client.PutAsJsonAsync("/api/fleet/connection-templates",
            Template(gatewayId: DemoFleet.ProductionGateway.Id, type: "Oracle", path: "db.example.test", pattern: " ", privacy: "Secret"), Cancel), HttpStatusCode.BadRequest);
        wrong.Errors.Keys.Order().ShouldBe(["gatewayId", "namePattern", "pathTemplate", "privacyLevel", "type"]);
        wrong.Errors["gatewayId"].ShouldBe(["Choose one of the gateways in scope."]);

        var saved = await Read<ConnectionTemplatesResponse>(await client.PutAsJsonAsync("/api/fleet/connection-templates", Template(type: "postgresql", privacy: null), Cancel));
        saved.Templates.ShouldHaveSingleItem().ShouldBe(new TemplateResponse(
            "-Pg", "PostgreSql", DemoFleet.UatGateway.Id, DemoFleet.UatGateway.Name, "db.example.test;{customer:lower}_prod", "None", "Basic", 0, 0, true));

        // Saving the same ending again replaces it.
        saved = await Read<ConnectionTemplatesResponse>(await client.PutAsJsonAsync("/api/fleet/connection-templates", Template(pattern: "-pg"), Cancel));
        saved.Templates.ShouldHaveSingleItem().PrivacyLevel.ShouldBe("Organizational");

        // The one way written down is what everything reads through, and the onboarding form is told about it.
        var binding = await Read<BindingResponse>(await client.GetAsync("/api/fleet/binding", Cancel));
        binding.Options.Select(x => x.NamePattern).ShouldBe(["-pg"]);
        (binding.Models.Pattern, binding.Paginated.Pattern).ShouldBe(("-pg", "-pg"));
        (await Read<PlanOptionsResponse>(await client.GetAsync("/api/plans/options", Cancel))).Connections.ShouldHaveSingleItem()
            .ShouldBe(new ConnectionTemplateResponse("-pg", "PostgreSql", DemoFleet.UatGateway.Name, "Basic", "db.example.test;{customer:lower}_prod", 0));

        var plan = await Read<PlanResponse>(await client.PostAsJsonAsync("/api/plans", new { kind = "Onboard", onboard = new { name = "Contoso" } }, Cancel), HttpStatusCode.Created);
        plan.Steps.Select(x => x.Action).ShouldBe(["create-workspace", "create-connection", "publish-item", "bind-to-connection"]);
        plan.Steps[1].Summary.ShouldStartWith($"Create connection ACME-PROD-Contoso-pg (PostgreSql) on gateway {DemoFleet.UatGateway.Name}, pointing at db.example.test;contoso_prod.");
        plan.Notes.ShouldNotContain(x => x.Contains("No connection is created"));
        // The demo fleet has no gateway to hand a credential to, so none is asked for.
        plan.CredentialsFor.ShouldBeEmpty();

        (await client.PostAsync($"/api/plans/{plan.Plan.Id}/apply", null, Cancel)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var attempt = 0; attempt < 600 && plan.Plan.Status is PlanStatus.Draft or PlanStatus.Running; attempt++)
        {
            await Task.Delay(100, Cancel);
            plan = (await client.GetFromJsonAsync<PlanResponse>($"/api/plans/{plan.Plan.Id}", Json, Cancel))!;
        }

        plan.Plan.Status.ShouldBe(PlanStatus.Succeeded, plan.Plan.Detail);

        // The import that follows the plan keeps the gateway, because it was chosen, and finds the connection on it.
        // The gateway also carries the connections of an estate that is not in scope. None of those is stored.
        FleetConnectionsResponse fleet = null!;
        for (var attempt = 0; attempt < 600; attempt++)
        {
            fleet = (await client.GetFromJsonAsync<FleetConnectionsResponse>("/api/fleet/connections", Json, Cancel))!;
            // The import stores connections before it has assigned workspaces to customers, so wait for both.
            if (fleet.Connections.Any(x => x.Customer is not null)) break;
            await Task.Delay(100, Cancel);
        }

        fleet.Gateways.ShouldHaveSingleItem().Name.ShouldBe(DemoFleet.UatGateway.Name);
        var connection = fleet.Connections.ShouldHaveSingleItem();
        (connection.Name, connection.Type, connection.Path, connection.Customer?.Name).ShouldBe(("ACME-PROD-Contoso-pg", "PostgreSql", "db.example.test;contoso_prod", "Contoso"));

        // Removing what was written down leaves the connection, and the fleet now shows how it is made.
        (await client.DeleteAsync("/api/fleet/connection-templates?namePattern=-nothing", Cancel)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var after = await Read<ConnectionTemplatesResponse>(await client.DeleteAsync("/api/fleet/connection-templates?namePattern=-PG", Cancel));
        after.Templates.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Declared.ShouldBeFalse(), x => x.NamePattern.ShouldBe("-pg"), x => x.Customers.ShouldBe(1), x => x.PathTemplate.ShouldBe("db.example.test;{customer:lower}_prod"));
    }
}
