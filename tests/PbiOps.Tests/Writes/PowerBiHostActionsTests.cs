using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Hosting;
using PbiOps.Core.Requests;
using PbiOps.Tests.Fleet;
using PbiOps.Tests.Requests;
using PbiOps.Writes;

namespace PbiOps.Tests.Writes;

/// <summary>The real embed-token and export calls, through Microsoft's SDK, against a stand-in for Power BI.</summary>
public sealed class PowerBiHostActionsTests : IDisposable
{
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid Report = Guid.Parse("d0000000-0000-4000-8000-000000000009");
    private const string Pbi = "https://api.powerbi.com/v1.0/myorg";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FakeTenant _tenant = new();
    private readonly InMemoryLedger _ledger = new();
    private readonly FakeTenant.Workspace _workspace;
    private readonly PowerBiHostActions _actions;

    public PowerBiHostActionsTests()
    {
        _workspace = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Alder") { CapacityId = Capacity });
        _actions = new PowerBiHostActions(new FakeCredential(), new WriteScope([Capacity], [_workspace.Id], []), _tenant, _ledger, new FakeTimeProvider());
    }

    public void Dispose() => _actions.Dispose();

    [Fact]
    public async Task An_embed_token_is_asked_for_to_view_one_report_as_one_person()
    {
        var model = Guid.NewGuid();

        var plain = await _actions.CreateEmbedTokenAsync(new EmbedRequest(_workspace.Id, Report, ReportKind.PowerBi, model, null, [], null), Cancel);
        var asSomeone = await _actions.CreateEmbedTokenAsync(
            new EmbedRequest(_workspace.Id, Report, ReportKind.PowerBi, model, "person@example.test", ["Sales"], 15), Cancel);
        await _actions.CreateEmbedTokenAsync(new EmbedRequest(_workspace.Id, Report, ReportKind.Paginated, null, "person@example.test", [], null), Cancel);

        plain.Token.ShouldBe($"H4sI.embed-token-for-{Report}");
        plain.ExpiresAt.ShouldBe(new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero));
        asSomeone.TokenId.ShouldNotBe(plain.TokenId);

        var bodies = _tenant.TokenRequests.Select(x => x.Body).ToList();
        // Only ever to view. Nobody is impersonated unless a person was named.
        bodies.ShouldAllBe(x => (string)x["accessLevel"]! == "View");
        (bodies[0]["identities"]?.AsArray().Count ?? 0).ShouldBe(0);
        var identity = bodies[1]["identities"]![0]!;
        ((string)identity["username"]!, identity["roles"]!.ToJsonString(), identity["datasets"]!.ToJsonString(), (int)bodies[1]["lifetimeInMinutes"]!)
            .ShouldBe(("person@example.test", """["Sales"]""", $"""["{model}"]""", 15));
        // A paginated report's identity names the report, not a model.
        bodies[2]["identities"]![0]!["reports"]!.ToJsonString().ShouldBe($"""["{Report}"]""");
    }

    [Fact]
    public async Task An_export_is_started_followed_and_fetched_by_an_id_that_is_not_address_safe()
    {
        var started = await _actions.StartExportAsync(
            new ExportRequest(_workspace.Id, Report, ReportKind.Paginated, "xlsx", [new("Month", "2026-11"), new("Region", "North"), new("Region", "South")]), Cancel);
        var running = await _actions.GetExportAsync(_workspace.Id, Report, started.Id, Cancel);
        var done = await _actions.GetExportAsync(_workspace.Id, Report, started.Id, Cancel);
        var file = await _actions.ReadExportAsync(_workspace.Id, Report, started.Id, Cancel);

        (started.Id, started.Status).ShouldBe(("Mi9C/5419i+PS4=", ExportStatus.Running));
        (running!.Status, running.PercentComplete).ShouldBe((ExportStatus.Running, 40));
        (done!.Status, done.PercentComplete, done.FileExtension).ShouldBe((ExportStatus.Succeeded, 100, ".pdf"));
        Encoding.UTF8.GetString(file!).ShouldBe("%PDF-1.7 exported");

        var body = _tenant.ExportRequests.ShouldHaveSingleItem().Body;
        ((string)body["format"]!).ShouldBe("XLSX");
        body["paginatedReportConfiguration"]!["parameterValues"]!.ToJsonString()
            .ShouldBe("""[{"name":"Month","value":"2026-11"},{"name":"Region","value":"North"},{"name":"Region","value":"South"}]""");

        (await _actions.GetExportAsync(_workspace.Id, Report, "no-such-export", Cancel)).ShouldBeNull();
        (await _actions.ReadExportAsync(_workspace.Id, Report, "no-such-export", Cancel)).ShouldBeNull();
        (await Should.ThrowAsync<ChangeFailedException>(() => _actions.StartExportAsync(new ExportRequest(_workspace.Id, Report, ReportKind.Paginated, "TIFF", []), Cancel)))
            .Message.ShouldBe("\"TIFF\" is not a format Power BI exports to.");
    }

    [Fact]
    public async Task Nothing_is_asked_about_a_workspace_that_is_out_of_scope_and_the_receipt_holds_no_address()
    {
        var elsewhere = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "SOMEONE-ELSE") { CapacityId = Guid.NewGuid() });

        var refused = await Should.ThrowAsync<ChangeFailedException>(() =>
            _actions.CreateEmbedTokenAsync(new EmbedRequest(elsewhere.Id, Report, ReportKind.PowerBi, null, null, [], null), Cancel));
        await Should.ThrowAsync<ChangeFailedException>(() => _actions.StartExportAsync(new ExportRequest(elsewhere.Id, Report, ReportKind.PowerBi, "PDF", []), Cancel));
        await _actions.CreateEmbedTokenAsync(new EmbedRequest(_workspace.Id, Report, ReportKind.PowerBi, null, null, [], null), Cancel);

        refused.Message.ShouldBe("PBI-Ops's own guard refused this request: That workspace is not in scope.");
        _tenant.Calls.ShouldHaveSingleItem();
        _ledger.Lines.Select(x => (x.Method, x.Outcome)).ShouldBe([("POST", RequestOutcome.Refused), ("POST", RequestOutcome.Refused), ("POST", RequestOutcome.Sent)]);
        _ledger.Lines[^1].Route.ShouldBe("groups/{ws}/reports/{id}/GenerateToken");
        // The token itself is never written anywhere.
        _ledger.Lines.ShouldAllBe(x => !x.Route.Contains("H4sI") && (x.Reason == null || !x.Reason.Contains("H4sI")));
    }

    [Fact]
    public async Task What_power_bi_answered_is_kept_with_a_refusal_and_a_wait_it_asked_for_is_passed_on()
    {
        var request = new EmbedRequest(_workspace.Id, Report, ReportKind.Paginated, null, null, [], null);

        _tenant.FailNext("GenerateToken$", HttpStatusCode.BadRequest, """{"error":{"code":"InvalidRequest","message":"not for someone in a tenant"}}""");
        var refused = await Should.ThrowAsync<ChangeFailedException>(() => _actions.CreateEmbedTokenAsync(request, Cancel));
        // The code is passed on, the message is not.
        (refused.Message, refused.Status).ShouldBe(("Power BI refused this (400, InvalidRequest).", 400));

        _tenant.FailNext("GenerateToken$", HttpStatusCode.TooManyRequests, retryAfter: 90);
        var slow = await Should.ThrowAsync<TransientChangeException>(() => _actions.CreateEmbedTokenAsync(request, Cancel));
        (slow.Message, slow.RetryAfter).ShouldBe(("Power BI asked to slow down.", TimeSpan.FromSeconds(90)));

        _tenant.FailNext("GenerateToken$", HttpStatusCode.ServiceUnavailable);
        var down = await Should.ThrowAsync<TransientChangeException>(() => _actions.CreateEmbedTokenAsync(request, Cancel));
        (down.Message, down.RetryAfter).ShouldBe(("Power BI did not answer properly (503).", null));

        // What PBI-Ops's own guard stops was never answered by Power BI, so there is no status to keep.
        var elsewhere = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "SOMEONE-ELSE") { CapacityId = Guid.NewGuid() });
        (await Should.ThrowAsync<ChangeFailedException>(() => _actions.CreateEmbedTokenAsync(request with { WorkspaceId = elsewhere.Id }, Cancel))).Status.ShouldBeNull();
    }

    [Theory]
    [InlineData("POST", "/groups/{ws}/reports/{id}/GenerateToken", true)]
    [InlineData("POST", "/groups/{ws}/reports/{id}/ExportTo", true)]
    [InlineData("GET", "/groups/{ws}/reports/{id}/exports/Mi9C%2F5419i%2BPS4%3D", true)]
    [InlineData("GET", "/groups/{ws}/reports/{id}/exports/Mi9C%2F5419i%2BPS4%3D/file", true)]
    // What can hand out tokens cannot change anything, and cannot reach anything a writer can.
    [InlineData("DELETE", "/groups/{ws}", false)]
    [InlineData("DELETE", "/groups/{ws}/reports/{id}", false)]
    [InlineData("POST", "/groups/{ws}/users", false)]
    [InlineData("POST", "/groups", false)]
    [InlineData("POST", "/GenerateToken", false)]
    [InlineData("POST", "/groups/{ws}/datasets/{id}/GenerateToken", false)]
    [InlineData("GET", "/groups/{ws}/reports/{id}/Export", false)]
    [InlineData("GET", "/groups/{ws}/reports/{id}/exports/a%2F..%2Fb%00", false)]
    [InlineData("GET", "/groups/{ws}/reports/{id}/exports/a/b/c", false)]
    public void The_host_actions_have_an_allow_list_of_their_own_four_routes_long(string method, string path, bool allowed)
    {
        var url = Pbi + path.Replace("{ws}", _workspace.Id.ToString()).Replace("{id}", Report.ToString());

        HostRouteAllowlist.Evaluate(new HttpMethod(method), new Uri(url), default, new WriteScope([Capacity], [_workspace.Id], [])).Allowed.ShouldBe(allowed, url);
        HostRouteAllowlist.RouteNames.Count.ShouldBe(4);
        // And the writer's list still has none of them.
        WriteRouteAllowlist.Evaluate(new HttpMethod(method), new Uri(url), default, new WriteScope([Capacity], [_workspace.Id], [])).Allowed.ShouldBe(!allowed && method != "GET" && !path.Contains("Token") && path != "/groups/{ws}/reports/{id}/Export" && !path.Contains("exports"));
    }

    [Fact]
    public void The_host_actions_are_locked_the_way_the_writer_is()
    {
        typeof(PowerBiHostActions).GetConstructors(BindingFlags.Public | BindingFlags.Instance).ShouldBeEmpty();
        typeof(PowerBiHostActions).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).ShouldHaveSingleItem()
            .GetParameters().Select(x => x.ParameterType).ShouldContain(typeof(HttpMessageHandler));
        // One door hands them out, the same one as for the writer, and it takes the permit that becomes the guard's scope.
        typeof(PowerBiHostActions).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(x => x.ReturnType == typeof(PowerBiHostActions) || typeof(IHostActions).IsAssignableFrom(x.ReturnType) && x.ReturnType != typeof(void))
            .Select(x => $"{x.DeclaringType!.Name}.{x.Name}")
            .ShouldBe(["WriteAssembly.CreateHostActions"]);
        typeof(WriteAssembly).GetMethod(nameof(WriteAssembly.CreateHostActions))!.GetParameters().Select(x => x.ParameterType).ShouldContain(typeof(PbiOps.PowerBi.WritePermit));

        // Everything the server can load: the simulator's host actions, and the guarded ones behind that door. No third kind.
        var seen = new HashSet<string>();
        var queue = new Queue<Assembly>([typeof(Program).Assembly]);
        var found = new List<Type>();
        while (queue.TryDequeue(out var assembly))
        {
            if (!seen.Add(assembly.GetName().Name!)) continue;
            found.AddRange(assembly.GetTypes().Where(x => x is { IsClass: true, IsAbstract: false } && typeof(IHostActions).IsAssignableFrom(x)));
            foreach (var reference in assembly.GetReferencedAssemblies().Where(x => x.Name!.StartsWith("PbiOps.", StringComparison.Ordinal))) queue.Enqueue(Assembly.Load(reference));
        }

        found.ShouldBe([typeof(PbiOps.Simulator.SimulatedHostActions), typeof(PowerBiHostActions)], ignoreOrder: true);
    }
}
