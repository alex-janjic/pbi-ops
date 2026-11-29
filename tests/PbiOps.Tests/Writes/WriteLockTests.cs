using System.Reflection;
using Microsoft.Extensions.Configuration;
using System.Runtime.CompilerServices;
using System.Text;
using PbiOps.PowerBi.Http;
using PbiOps.Writes;

namespace PbiOps.Tests.Writes;

/// <summary>
/// The code that can change Power BI is fenced in, and these tests are the
/// fence in a form that fails if someone moves it without meaning to: one
/// place in the server reaches it, it has one door, and every request it sends
/// is checked against a fixed list of routes and the scope it was given.
/// </summary>
public sealed class WriteLockTests
{
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid Workspace = Guid.Parse("b0000000-0000-4000-8000-000000000001");
    private static readonly Guid Gateway = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    private static readonly Guid Item = Guid.Parse("d0000000-0000-4000-8000-000000000001");
    private static readonly WriteScope Scope = new([Capacity], [Workspace], [Gateway]);

    private const string Pbi = "https://api.powerbi.com/v1.0/myorg";

    private static string RepositoryRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    private static RouteDecision Evaluate(string method, string url, string? body = null) =>
        WriteRouteAllowlist.Evaluate(new HttpMethod(method), new Uri(url), body is null ? default : Encoding.UTF8.GetBytes(body), Scope);

    [Fact]
    public void One_class_in_the_server_reaches_the_write_assembly_and_nothing_else_leads_to_it()
    {
        var root = RepositoryRoot();

        // The server is built with the write assembly: changing Power BI is part of the product.
        var project = File.ReadAllText(Path.Combine(root, "apps", "server", "PbiOps.Server.csproj"));
        project.Split("PbiOps.Writes.csproj").Length.ShouldBe(2, "exactly one reference");
        project.ShouldNotContain("Condition=");
        typeof(Program).Assembly.GetReferencedAssemblies().Select(x => x.Name).ShouldContain("PbiOps.Writes");

        // One class names it. Every other part of the server asks that class, which decides what may be changed.
        var mentions = Directory.EnumerateFiles(Path.Combine(root, "apps", "server"), "*.cs", SearchOption.AllDirectories)
            .Where(x => !x.Contains("/bin/") && !x.Contains("/obj/") && !x.Contains("\\bin\\") && !x.Contains("\\obj\\"))
            .Where(x => File.ReadAllText(x).Contains("PbiOps.Writes")).Select(x => Path.GetFileName(x)).ToList();
        mentions.ShouldBe(["RealWrites.cs"]);

        // And nothing else the server is built from leads to it: what reads cannot write.
        foreach (var name in new[] { "PbiOps.Core", "PbiOps.Data", "PbiOps.PowerBi", "PbiOps.Simulator" })
        {
            File.ReadAllText(Path.Combine(root, "src", name, name + ".csproj")).ShouldNotContain("PbiOps.Writes.csproj");
        }

        File.ReadAllText(Path.Combine(root, "apps", "cli", "PbiOps.Cli.csproj")).ShouldNotContain("PbiOps.Writes.csproj");
    }

    [Fact]
    public void Whoever_runs_the_server_can_hold_every_connection_back_and_a_mistyped_limit_stops_it()
    {
        static PbiOps.Server.Changes.WriteOptions Read(string? mode) => PbiOps.Server.Changes.WriteOptions.Read(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Writes:Mode"] = mode }).Build());

        // Not set: each connection's owner decides.
        Read(null).Mode.ShouldBe(PbiOps.Server.Changes.WriteMode.On);
        Read("  ").Mode.ShouldBe(PbiOps.Server.Changes.WriteMode.On);
        Read("on").Mode.ShouldBe(PbiOps.Server.Changes.WriteMode.On);
        Read("off").Mode.ShouldBe(PbiOps.Server.Changes.WriteMode.Off);
        Read("ManagedOnly").Mode.ShouldBe(PbiOps.Server.Changes.WriteMode.ManagedOnly);
        // Someone who set this meant to limit the server. A value that is not understood stops it instead of being guessed at.
        foreach (var unknown in new[] { "All", "true", "false", "0", "1", "Everything", "ReadOnly", "None" })
        {
            Should.Throw<InvalidOperationException>(() => Read(unknown)).Message.ShouldContain("It must be On, ManagedOnly or Off.");
        }

        Enum.GetNames<PbiOps.Server.Changes.WriteMode>().ShouldBe(["Off", "ManagedOnly", "On"]);
    }

    [Fact]
    public void The_narrower_of_what_the_owner_chose_and_what_the_server_was_started_with_counts()
    {
        static PbiOps.Core.Connections.ConnectionMode Effective(PbiOps.Server.Changes.WriteMode ceiling, PbiOps.Core.Connections.ConnectionMode chosen)
        {
            var connection = PbiOps.Core.Connections.Connection.CreateAzureCli(Guid.NewGuid(), "someone@example.test", DateTimeOffset.UtcNow);
            connection.SetMode(chosen);
            return new PbiOps.Server.Changes.RealWrites(new(ceiling), null!, null!, null!, TimeProvider.System, null!).ModeFor(connection);
        }

        var modes = Enum.GetValues<PbiOps.Core.Connections.ConnectionMode>();
        modes.Select(x => Effective(PbiOps.Server.Changes.WriteMode.On, x)).ShouldBe(modes);
        modes.Select(x => Effective(PbiOps.Server.Changes.WriteMode.Off, x)).ShouldAllBe(x => x == PbiOps.Core.Connections.ConnectionMode.ReadOnly);
        modes.Select(x => Effective(PbiOps.Server.Changes.WriteMode.ManagedOnly, x)).ShouldBe(
            [PbiOps.Core.Connections.ConnectionMode.ReadOnly, PbiOps.Core.Connections.ConnectionMode.ManagedOnly, PbiOps.Core.Connections.ConnectionMode.ManagedOnly]);

        // A connection starts able to change what is in scope; one made before that existed was stored as read-only and stays so.
        PbiOps.Core.Connections.Connection.CreateAzureCli(null, null, DateTimeOffset.UtcNow).Mode.ShouldBe(PbiOps.Core.Connections.ConnectionMode.ReadWrite);
    }

    [Fact]
    public void The_writer_has_one_door_and_nothing_in_the_write_assembly_opens_a_network_of_its_own()
    {
        typeof(PowerBiFleetWriter).GetConstructors(BindingFlags.Public | BindingFlags.Instance).ShouldBeEmpty();
        typeof(PowerBiFleetWriter).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).ShouldHaveSingleItem()
            .GetParameters().Select(x => x.ParameterType).ShouldContain(typeof(HttpMessageHandler));
        typeof(PowerBiHostActions).GetConstructors(BindingFlags.Public | BindingFlags.Instance).ShouldBeEmpty();

        // The one door: it takes the permit that becomes the guard's scope, and nothing else in the assembly hands a writer out.
        var doors = typeof(PowerBiFleetWriter).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(x => typeof(PbiOps.Core.Changes.IFleetWriter).IsAssignableFrom(x.ReturnType) || typeof(PbiOps.Core.Hosting.IHostActions).IsAssignableFrom(x.ReturnType)
                || x.ReturnType == typeof(Task<PowerBiFleetWriter>))
            .Select(x => $"{x.DeclaringType!.Name}.{x.Name}").Order().ToList();
        doors.ShouldBe(["WriteAssembly.CreateHostActions", "WriteAssembly.CreateWriter"]);
        typeof(WriteAssembly).GetMethod(nameof(WriteAssembly.CreateWriter))!.GetParameters().Select(x => x.ParameterType).ShouldContain(typeof(PbiOps.PowerBi.WritePermit));

        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src", "PbiOps.Writes"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains("/bin/") || file.Contains("/obj/")) continue;
            var text = File.ReadAllText(file);
            foreach (var type in new[] { "SocketsHttpHandler", "HttpClientHandler", "IHttpClientFactory", "AddHttpClient", "MicrosoftHttp.CreateHandler", "WebRequest", "TcpClient" })
            {
                text.ShouldNotContain(type, customMessage: Path.GetFileName(file));
            }

            // The network comes from the one place that makes one, and only the door asks for it.
            if (Path.GetFileName(file) != "WriteAssembly.cs") text.ShouldNotContain("MicrosoftHttp.", customMessage: Path.GetFileName(file));
        }
    }

    [Theory]
    [InlineData("DELETE", "/groups/{theirs}")]
    [InlineData("POST", "/groups/{theirs}/users")]
    [InlineData("PUT", "/groups/{theirs}/users")]
    [InlineData("DELETE", "/groups/{theirs}/users/{id}")]
    [InlineData("POST", "/groups/{theirs}/AssignToCapacity")]
    [InlineData("POST", "/groups/{theirs}/imports?datasetDisplayName=Sales.pbix&nameConflict=CreateOrOverwrite")]
    [InlineData("GET", "/groups/{theirs}/reports")]
    [InlineData("DELETE", "/groups/{theirs}/reports/{id}")]
    [InlineData("DELETE", "/groups/{theirs}/datasets/{id}")]
    [InlineData("POST", "/groups/{theirs}/datasets/{id}/Default.TakeOver")]
    [InlineData("POST", "/groups/{theirs}/datasets/{id}/Default.BindToGateway")]
    [InlineData("POST", "/groups/{theirs}/reports/{id}/Default.TakeOver")]
    [InlineData("POST", "/groups/{theirs}/datasets/{id}/refreshes")]
    [InlineData("PATCH", "/groups/{theirs}/datasets/{id}/refreshSchedule")]
    [InlineData("GET", "/gateways/{gw}")]
    [InlineData("POST", "/gateways/{gw}/datasources")]
    [InlineData("DELETE", "/gateways/{gw}/datasources/{id}")]
    public void When_only_its_own_workspaces_may_be_changed_everything_that_was_there_before_is_refused(string method, string path)
    {
        // The scope the server hands over in that mode: the capacity, the one workspace PBI-Ops made, and no gateway.
        var mine = Guid.Parse("b0000000-0000-4000-8000-0000000000aa");
        var own = new WriteScope([Capacity], [mine], []) { OnlyOwnWorkspaces = true };
        var body = path.EndsWith("AssignToCapacity") ? $$"""{"capacityId":"{{Capacity}}"}""" : path.EndsWith("BindToGateway") ? $$"""{"gatewayObjectId":"{{Gateway}}"}""" : null;

        RouteDecision At(Guid workspace) => WriteRouteAllowlist.Evaluate(
            new HttpMethod(method),
            new Uri(Pbi + path.Replace("{theirs}", workspace.ToString()).Replace("{gw}", Gateway.ToString()).Replace("{id}", Item.ToString())),
            body is null ? default : Encoding.UTF8.GetBytes(body), own);

        // An existing workspace, and the gateway, are refused whatever is asked of them.
        At(Workspace).Allowed.ShouldBeFalse();
        // The same request for the workspace PBI-Ops made passes, unless it needs the gateway.
        if (!path.Contains("gateways") && !path.EndsWith("BindToGateway")) At(mine).Allowed.ShouldBeTrue();
        else At(mine).Allowed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("GET", "/groups?$filter=name%20eq%20'x'")]
    [InlineData("POST", "/groups?workspaceV2=True")]
    [InlineData("DELETE", "/groups/{ws}")]
    [InlineData("POST", "/groups/{ws}/users")]
    [InlineData("PUT", "/groups/{ws}/users")]
    [InlineData("DELETE", "/groups/{ws}/users/person%40example.test")]
    [InlineData("DELETE", "/groups/{ws}/users/{id}")]
    [InlineData("GET", "/groups/{ws}/reports")]
    [InlineData("GET", "/groups/{ws}/datasets")]
    [InlineData("GET", "/groups/{ws}/imports/{id}")]
    [InlineData("POST", "/groups/{ws}/imports?datasetDisplayName=Sales.pbix&nameConflict=CreateOrOverwrite")]
    [InlineData("DELETE", "/groups/{ws}/reports/{id}")]
    [InlineData("DELETE", "/groups/{ws}/datasets/{id}")]
    [InlineData("POST", "/groups/{ws}/datasets/{id}/Default.TakeOver")]
    [InlineData("POST", "/groups/{ws}/reports/{id}/Default.TakeOver")]
    [InlineData("GET", "/groups/{ws}/reports/{id}/datasources")]
    [InlineData("POST", "/groups/{ws}/datasets/{id}/refreshes")]
    [InlineData("GET", "/groups/{ws}/datasets/{id}/refreshSchedule")]
    [InlineData("PATCH", "/groups/{ws}/datasets/{id}/refreshSchedule")]
    [InlineData("GET", "/gateways/{gw}")]
    [InlineData("GET", "/gateways/{gw}/datasources")]
    [InlineData("POST", "/gateways/{gw}/datasources")]
    [InlineData("DELETE", "/gateways/{gw}/datasources/{id}")]
    public void What_the_writer_needs_is_allowed_inside_the_scope(string method, string path)
    {
        var url = Pbi + path.Replace("{ws}", Workspace.ToString()).Replace("{gw}", Gateway.ToString()).Replace("{id}", Item.ToString());

        Evaluate(method, url).Allowed.ShouldBeTrue(url);

        // The same request about a workspace or gateway that is not in scope is refused.
        var outside = Pbi + path.Replace("{ws}", Guid.NewGuid().ToString()).Replace("{gw}", Guid.NewGuid().ToString()).Replace("{id}", Item.ToString());
        if (outside != url) Evaluate(method, outside).Reason!.ShouldEndWith("is not in scope.");
    }

    [Theory]
    // Things a writer has no business doing.
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/GenerateToken", "not on the write allow-list")]
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/reports/{id}/ExportTo", "not on the write allow-list")]
    [InlineData("GET", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/reports/{id}/Export", "not on the write allow-list")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/gateways/{gw}", "DELETE is not allowed on this route")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/capacities/{id}", "not on the write allow-list")]
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/admin/workspaces/getInfo", "not on the write allow-list")]
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/datasets/{id}/Default.SetAllConnections", "not on the write allow-list")]
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/datasets/{id}/executeQueries", "not on the write allow-list")]
    [InlineData("PATCH", "https://api.powerbi.com/v1.0/myorg/groups/{ws}", "PATCH is not allowed on this route")]
    // Other places.
    [InlineData("POST", "https://api.fabric.microsoft.com/v1/workspaces", "only ever sent to the Power BI API")]
    [InlineData("POST", "https://evil.example/v1.0/myorg/groups", "only ever sent to the Power BI API")]
    [InlineData("POST", "http://api.powerbi.com/v1.0/myorg/groups", "Only HTTPS")]
    [InlineData("POST", "https://api.powerbi.com:8443/v1.0/myorg/groups", "non-standard port")]
    [InlineData("POST", "https://user:pw@api.powerbi.com/v1.0/myorg/groups", "Credentials in the address")]
    // Tricks with the address.
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/../{id}", "encoded, relative or empty")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups/{ws}%2F..%2F{id}", "encoded, relative or empty")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups//{ws}", "encoded, relative or empty")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/users/a%2Fb", "encoded, relative or empty")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/users/a;b", "not on the write allow-list")]
    [InlineData("POST", "https://api.powerbi.com/v1.0/myorg/groups/{ws}/imports?datasetDisplayName=a.pbix&subfolderObjectId=x", "'subfolderObjectId' is not allowed")]
    [InlineData("GET", "https://api.powerbi.com/v1.0/myorg/groups?$filter=a&$filter=b", "malformed or repeats")]
    [InlineData("DELETE", "https://api.powerbi.com/v1.0/myorg/groups/not-a-guid", "not on the write allow-list")]
    public void Everything_else_is_refused(string method, string url, string reason)
    {
        var decision = Evaluate(method, url.Replace("{ws}", Workspace.ToString()).Replace("{gw}", Gateway.ToString()).Replace("{id}", Item.ToString()));

        decision.Allowed.ShouldBeFalse();
        decision.Reason!.ShouldContain(reason);
    }

    [Fact]
    public void A_capacity_or_gateway_named_in_a_body_must_be_in_scope_too()
    {
        var assign = $"{Pbi}/groups/{Workspace}/AssignToCapacity";
        Evaluate("POST", assign, $$"""{"capacityId":"{{Capacity}}"}""").Allowed.ShouldBeTrue();
        Evaluate("POST", assign, $$"""{"capacityId":"{{Guid.NewGuid()}}"}""").Reason.ShouldBe("That capacity is not in scope.");
        Evaluate("POST", assign, """{"capacityId":"00000000-0000-0000-0000-000000000000"}""").Reason.ShouldBe("That capacity is not in scope.");
        Evaluate("POST", assign, "{}").Reason.ShouldBe("That capacity is not in scope.");
        Evaluate("POST", assign, "not json").Reason.ShouldBe("The request body is not valid JSON.");

        var bind = $"{Pbi}/groups/{Workspace}/datasets/{Item}/Default.BindToGateway";
        Evaluate("POST", bind, $$"""{"gatewayObjectId":"{{Gateway}}","datasourceObjectIds":[]}""").Allowed.ShouldBeTrue();
        Evaluate("POST", bind, $$"""{"gatewayObjectId":"{{Guid.NewGuid()}}"}""").Reason.ShouldBe("That gateway is not in scope.");
        Evaluate("POST", $"{Pbi}/groups/{Workspace}/reports/{Item}/Default.BindToGateway", "[]").Reason.ShouldBe("The request body is not an object.");
    }

    [Fact]
    public async Task A_file_can_only_be_sent_when_publishing_a_report()
    {
        using var client = new HttpClient(new WriteGuard(Scope) { InnerHandler = new Requests.StubNetwork() });
        using var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "x.bin" } };

        var refused = await Should.ThrowAsync<RequestRefusedException>(() => client.PostAsync($"{Pbi}/groups/{Workspace}/users", form, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe("A file may only be sent when publishing a report.");
    }

    [Fact]
    public void The_list_of_write_routes_is_what_it_is_expected_to_be()
    {
        // Adding a route widens what the product could do to a tenant. This list makes that a visible change.
        WriteRouteAllowlist.RouteNames.Order().ShouldBe(new[]
        {
            "DELETE gateways/{gw}/datasources/{id}", "DELETE groups/{ws}", "DELETE groups/{ws}/datasets/{id}", "DELETE groups/{ws}/reports/{id}",
            "DELETE groups/{ws}/users/{user}", "GET gateways/{gw}", "GET gateways/{gw}/datasources", "GET groups", "GET groups/{ws}/datasets",
            "GET groups/{ws}/datasets/{id}/refreshSchedule", "GET groups/{ws}/imports/{id}", "GET groups/{ws}/reports", "GET groups/{ws}/reports/{id}/datasources",
            "PATCH groups/{ws}/datasets/{id}/refreshSchedule", "POST gateways/{gw}/datasources", "POST groups", "POST groups/{ws}/AssignToCapacity",
            "POST groups/{ws}/datasets/{id}/Default.BindToGateway", "POST groups/{ws}/datasets/{id}/Default.TakeOver", "POST groups/{ws}/datasets/{id}/refreshes",
            "POST groups/{ws}/imports", "POST groups/{ws}/reports/{id}/Default.BindToGateway", "POST groups/{ws}/reports/{id}/Default.TakeOver",
            "POST groups/{ws}/users", "PUT groups/{ws}/users",
        }.Order());
    }
}
