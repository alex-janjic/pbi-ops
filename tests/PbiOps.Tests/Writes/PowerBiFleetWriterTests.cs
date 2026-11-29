using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.Tests.Fleet;
using PbiOps.Tests.Requests;
using PbiOps.Writes;

namespace PbiOps.Tests.Writes;

/// <summary>
/// The real writer, through Microsoft's SDK, against a stand-in for Power BI.
/// Nothing here reaches the network: the writer is given the stand-in as its network.
/// </summary>
public sealed class PowerBiFleetWriterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Capacity = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid OtherCapacity = Guid.Parse("c0000000-0000-4000-8000-000000000002");
    private static readonly Guid Gateway = Guid.Parse("a0000000-0000-4000-8000-000000000001");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class Releases : IReleaseStore
    {
        public Dictionary<Guid, (Release, byte[])> Files { get; } = [];

        public Guid Add(CatalogKey key, string fileName, string content = "file-bytes")
        {
            var release = Release.Create(Guid.NewGuid(), key, "2.0", fileName, content.Length, "00", "owner@example.com", Now);
            Files[release.Id] = (release, Encoding.UTF8.GetBytes(content));
            return release.Id;
        }

        public Task<(Release Release, byte[] Content)?> ReadAsync(Guid releaseId, CancellationToken cancellationToken) =>
            Task.FromResult<(Release, byte[])?>(Files.TryGetValue(releaseId, out var found) ? found : null);
    }

    private readonly FakeTenant _tenant = new();
    private readonly InMemoryLedger _ledger = new();
    private readonly FakeTimeProvider _time = new(Now);

    // The writer waits on the clock while Power BI publishes. The clock here is fake, so something has to move it.
    private readonly Timer _clock;
    private readonly Releases _releases = new();
    private readonly FakeTenant.Workspace _workspace;
    private readonly PowerBiFleetWriter _writer;

    public PowerBiFleetWriterTests()
    {
        _workspace = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Alder") { CapacityId = Capacity });
        _writer = new PowerBiFleetWriter(
            new FakeCredential(), new WriteScope([Capacity], [_workspace.Id], [Gateway]), _tenant, _ledger, _releases, _time);
        _clock = new Timer(_ => _time.Advance(TimeSpan.FromSeconds(2)), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(2));
    }

    public void Dispose()
    {
        _clock.Dispose();
        _writer.Dispose();
    }

    private ItemRef Home => ItemRef.Existing(_workspace.Id);

    private Task<OperationOutcome> Apply(FleetOperation operation, ConnectionCredential? credential = null) => _writer.ApplyAsync(operation, credential, Cancel);

    private List<string> Calls => [.. _tenant.Calls.Select(x => $"{x.Method} {x.Path.Replace("/v1.0/myorg/", "")}")];

    /* ------------------------------ Workspaces ------------------------------ */

    [Fact]
    public async Task A_workspace_is_created_and_put_on_its_capacity_and_asking_again_changes_nothing()
    {
        var create = new CreateWorkspace("ACME-PROD-Birch", Capacity, "capacity");

        var id = (await Apply(create)).CreatedId!.Value;
        var again = (await Apply(create)).CreatedId;

        again.ShouldBe(id);
        var created = _tenant.Workspaces[id];
        (created.Name, created.CapacityId).ShouldBe(("ACME-PROD-Birch", Capacity));
        _tenant.Workspaces.Values.Count(x => x.Name == "ACME-PROD-Birch").ShouldBe(1);
        // The second time it is found by name and nothing is sent that would change it.
        Calls.ShouldBe(["GET groups", "POST groups", $"POST groups/{id}/AssignToCapacity", "GET groups"]);

        // The writer may now work in the workspace it made, though it was not in scope before.
        await Apply(new GrantAccess(ItemRef.Existing(id), "ACME-PROD-Birch", "admins-id", "Admins", PrincipalKind.Group, "Admin"));
        created.Users["admins-id"].ShouldBe(("Admin", "Group"));
    }

    [Fact]
    public async Task A_workspace_of_the_same_name_on_someone_elses_capacity_is_left_alone()
    {
        var theirs = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Birch") { CapacityId = OtherCapacity });

        var refused = await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateWorkspace("ACME-PROD-Birch", Capacity, "capacity")));

        refused.Message.ShouldBe("A workspace called ACME-PROD-Birch exists already on another capacity. It is left alone.");
        theirs.CapacityId.ShouldBe(OtherCapacity);
        Calls.ShouldBe(["GET groups"]);
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateWorkspace("X", OtherCapacity, "elsewhere")))).Message.ShouldBe("Capacity elsewhere is not in scope.");
    }

    [Fact]
    public async Task Access_is_given_and_someone_who_has_it_already_just_gets_the_role_made_right()
    {
        _workspace.Users["old@example.test"] = ("Viewer", "User");

        await Apply(new GrantAccess(Home, _workspace.Name, "app-id", "Fleet Service", PrincipalKind.App, "Admin"));
        await Apply(new GrantAccess(Home, _workspace.Name, "old@example.test", "Old Hand", PrincipalKind.User, "contributor"));

        _workspace.Users["app-id"].ShouldBe(("Admin", "App"));
        _workspace.Users["old@example.test"].ShouldBe(("Contributor", "User"));
        Calls.ShouldBe([$"POST groups/{_workspace.Id}/users", $"POST groups/{_workspace.Id}/users", $"PUT groups/{_workspace.Id}/users"]);

        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new GrantAccess(Home, _workspace.Name, "x", "X", PrincipalKind.User, "Owner"))))
            .Message.ShouldBe("\"Owner\" is not a workspace role Power BI knows.");
    }

    [Fact]
    public async Task Removing_what_is_already_gone_is_not_an_error()
    {
        _workspace.Users["guest@example.test"] = ("Viewer", "User");
        var report = Guid.NewGuid();
        _workspace.Reports[report] = ("Old", "PaginatedReport", null);

        await Apply(new RevokeAccess(Home, _workspace.Name, "guest@example.test", "Guest"));
        await Apply(new RevokeAccess(Home, _workspace.Name, "guest@example.test", "Guest"));
        await Apply(new DeleteItem(_workspace.Id, _workspace.Name, report, "Old", CatalogKind.PaginatedReport));
        await Apply(new DeleteItem(_workspace.Id, _workspace.Name, report, "Old", CatalogKind.PaginatedReport));
        await Apply(new DeleteItem(_workspace.Id, _workspace.Name, Guid.NewGuid(), "Never", CatalogKind.SemanticModel));
        await Apply(new DeleteWorkspace(Home, _workspace.Name, 0, 0));

        _tenant.Workspaces.ShouldNotContainKey(_workspace.Id);
        Calls.Count(x => x.StartsWith("DELETE")).ShouldBe(6);
    }

    /* ------------------------------ Connections ------------------------------ */

    [Fact]
    public async Task A_connection_is_created_with_its_credential_encrypted_for_the_gateway()
    {
        var create = new CreateConnection("ACME-PROD-Alder-Warehouse", "PostgreSQL", Gateway, "gateway", "db.internal;alder_prod", "Basic");

        var id = (await Apply(create, new ConnectionCredential("reporting", "s3cret-value"))).CreatedId!.Value;

        var source = _tenant.Datasources.ShouldHaveSingleItem();
        (source.Id, source.GatewayId, source.Name, source.Type).ShouldBe((id, Gateway, "ACME-PROD-Alder-Warehouse", "PostgreSql"));
        source.ConnectionDetails.ShouldBe("""{"server":"db.internal","database":"alder_prod"}""");

        var sent = _tenant.Bodies.Single(x => x.Route.EndsWith("/datasources")).Body["credentialDetails"]!;
        ((string)sent["credentialType"]!, (string)sent["encryptedConnection"]!, (string)sent["encryptionAlgorithm"]!).ShouldBe(("Basic", "Encrypted", "RSA-OAEP"));
        var wire = _tenant.Bodies.Single(x => x.Route.EndsWith("/datasources")).Body.ToJsonString();
        wire.ShouldNotContain("s3cret-value");
        wire.ShouldNotContain("reporting");
        // Only the gateway, which holds the private key, can read it. The stand-in does, and finds exactly the credential.
        _tenant.ReadCredential((string)sent["credentials"]!).ShouldBe(
            """{"credentialData":[{"name":"username","value":"reporting"},{"name":"password","value":"s3cret-value"}]}""");

        // Asked again, with no credential at hand: it is there, so nothing is created and none is needed.
        (await Apply(create)).CreatedId.ShouldBe(id);
        _tenant.Datasources.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_odbc_connection_keeps_its_connection_string_and_an_unknown_kind_is_left_to_a_person()
    {
        await Apply(new CreateConnection("ACME-PROD-Alder-Odbc", "Odbc", Gateway, "gateway", "driver={ODBC Driver 18 for SQL Server};server=db.internal;database=alder", "Basic"),
            new ConnectionCredential("u", "p"));

        var source = _tenant.Datasources.ShouldHaveSingleItem();
        (source.Type, source.ConnectionDetails).ShouldBe(("ODBC", """{"connectionString":"driver={ODBC Driver 18 for SQL Server};server=db.internal;database=alder"}"""));

        var secret = new ConnectionCredential("u", "p");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateConnection("New", "PostgreSql", Gateway, "g", "db;alder", "Basic"))))
            .Message.ShouldBe("Connection New needs its credential. Continue the plan and supply it.");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateConnection("New", "PostgreSql", Gateway, "g", "db;<database>", "Basic"), secret)))
            .Message.ShouldBe("Where connection New points is not complete.");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateConnection("New", "PostgreSql", Gateway, "g", "only-a-server", "Basic"), secret)))
            .Message.ShouldContain("must be a server and a database");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateConnection("New", "Snowflake", Gateway, "g", "a;b", "Basic"), secret)))
            .Message.ShouldBe("PBI-Ops does not know how to create a Snowflake connection. Create it in Power BI.");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new CreateConnection("New", "PostgreSql", null, null, "a;b", "Basic"), secret)))
            .Message.ShouldBe("Connection New has no gateway to be created on.");
        _tenant.Datasources.Count.ShouldBe(1);

        await Apply(new DeleteConnection(source.Id, Gateway, source.Name));
        await Apply(new DeleteConnection(source.Id, Gateway, source.Name));
        _tenant.Datasources.ShouldBeEmpty();
    }

    /* --------------------------- Reports and models --------------------------- */

    [Fact]
    public async Task An_interactive_report_is_published_over_whatever_is_there_and_waited_for()
    {
        var release = _releases.Add(new CatalogKey("Sales-Analysis", CatalogKind.PowerBiReport), "anything.PBIX", "PK-file-bytes");
        var publish = new PublishItem(Home, _workspace.Name, "Sales-Analysis", CatalogKind.PowerBiReport, release, "2.0", false);
        _tenant.PublishingPolls = 2;

        var first = (await Apply(publish)).CreatedId!.Value;
        var second = (await Apply(publish)).CreatedId!.Value;

        second.ShouldBe(first);
        _tenant.Imports.ShouldBe([("Sales-Analysis.pbix", "CreateOrOverwrite", _tenant.Imports[0].Bytes), ("Sales-Analysis.pbix", "CreateOrOverwrite", _tenant.Imports[0].Bytes)]);
        _tenant.Imports[0].Bytes.ShouldBeGreaterThan("PK-file-bytes".Length);
        _workspace.Reports[first].ShouldBe(("Sales-Analysis", "PowerBIReport", _workspace.Reports[first].DatasetId));
        _workspace.Datasets.Values.ShouldBe(["Sales-Analysis"]);
        // It asked how the publish was going until Power BI said it was done.
        Calls.Count(x => x.Contains("/imports/")).ShouldBe(6);
    }

    [Fact]
    public async Task A_paginated_report_is_created_when_new_and_overwritten_when_there()
    {
        var release = _releases.Add(new CatalogKey("Statement", CatalogKind.PaginatedReport), "Statement.rdl");
        var publish = new PublishItem(Home, _workspace.Name, "Statement", CatalogKind.PaginatedReport, release, "2.0", false);

        var first = (await Apply(publish)).CreatedId;
        var second = (await Apply(publish)).CreatedId;

        second.ShouldBe(first);
        _tenant.Imports.Select(x => (x.DisplayName, x.NameConflict)).ShouldBe([("Statement.rdl", "Abort"), ("Statement.rdl", "Overwrite")]);
        _workspace.Reports.Values.ShouldBe([("Statement", "PaginatedReport", null)]);
    }

    [Fact]
    public async Task A_publish_that_power_bi_fails_or_never_finishes_is_said_so()
    {
        var release = _releases.Add(new CatalogKey("Statement", CatalogKind.PaginatedReport), "Statement.rdl");
        var publish = new PublishItem(Home, _workspace.Name, "Statement", CatalogKind.PaginatedReport, release, "2.0", false);

        _tenant.ImportOutcome = "Failed";
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(publish))).Message.ShouldBe("Power BI could not publish Statement (RequestedFileIsEncryptedOrCorrupted).");

        _tenant.ImportOutcome = "Succeeded";
        _tenant.PublishingPolls = 10_000;
        (await Should.ThrowAsync<TransientChangeException>(() => Apply(publish))).Message.ShouldBe("Power BI is still publishing Statement.");

        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(publish with { ReleaseId = Guid.NewGuid() })))
            .Message.ShouldStartWith("Release 2.0 of Statement is no longer there.");
    }

    [Fact]
    public async Task A_model_is_taken_over_and_pointed_at_the_connection_found_by_id_or_by_name()
    {
        var model = Guid.NewGuid();
        _workspace.Datasets[model] = "Sales-Analysis";
        var connection = Guid.NewGuid();

        await Apply(new BindToConnection(Home, _workspace.Name, model, "Sales-Analysis", CatalogKind.SemanticModel, ItemRef.Existing(connection), "c", Gateway));
        await Apply(new BindToConnection(Home, _workspace.Name, null, "Sales-Analysis", CatalogKind.SemanticModel, ItemRef.Existing(connection), "c", Gateway));

        _tenant.ModelBindings.Count.ShouldBe(2);
        _tenant.ModelBindings.ShouldAllBe(x => x.DatasetId == model.ToString() && x.Gateway == Gateway && x.Datasources.SequenceEqual(new[] { connection }));
        _tenant.TakenOver.ShouldBe([model.ToString(), model.ToString()]);

        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(
            new BindToConnection(Home, _workspace.Name, null, "Missing", CatalogKind.SemanticModel, ItemRef.Existing(connection), "c", Gateway))))
            .Message.ShouldBe("Semantic model Missing is not in ACME-PROD-Alder.");
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(
            new BindToConnection(Home, _workspace.Name, model, "Sales-Analysis", CatalogKind.SemanticModel, ItemRef.Existing(connection), "c"))))
            .Message.ShouldBe("It is not known which gateway connection c is on.");
    }

    [Fact]
    public async Task A_paginated_report_has_every_one_of_its_data_sources_pointed_at_the_connection()
    {
        var report = Guid.NewGuid();
        _workspace.Reports[report] = ("Statement", "PaginatedReport", null);
        var connection = Guid.NewGuid();

        await Apply(new BindToConnection(Home, _workspace.Name, null, "Statement", CatalogKind.PaginatedReport, ItemRef.Existing(connection), "c", Gateway));

        var binding = _tenant.ReportBindings.ShouldHaveSingleItem();
        (binding.ReportId, binding.Gateway).ShouldBe((report, Gateway));
        binding.Details.ShouldBe([("ReportData", connection), ("Lookup", connection)]);
        _tenant.TakenOver.ShouldBe([report.ToString()]);
    }

    [Fact]
    public async Task A_refresh_is_started_and_a_schedule_is_switched_on_with_its_days_and_times_kept()
    {
        var model = Guid.NewGuid();
        _workspace.Datasets[model] = "Sales";
        _tenant.Schedules[model.ToString()] = new() { ["days"] = new System.Text.Json.Nodes.JsonArray("Monday", "Thursday"), ["times"] = new System.Text.Json.Nodes.JsonArray("07:00"), ["enabled"] = false, ["localTimeZoneId"] = "UTC" };

        await Apply(new RefreshModel(_workspace.Id, _workspace.Name, model, "Sales"));
        await Apply(new EnableRefreshSchedule(_workspace.Id, _workspace.Name, model, "Sales"));
        await Apply(new EnableRefreshSchedule(_workspace.Id, _workspace.Name, model, "Sales"));

        _tenant.Refreshed.ShouldBe([model.ToString()]);
        ((string)_tenant.Bodies.Single(x => x.Route.EndsWith("/refreshes")).Body["notifyOption"]!).ShouldBe("NoNotification");
        var schedule = _tenant.Schedules[model.ToString()];
        ((bool)schedule["enabled"]!, schedule["days"]!.ToJsonString(), schedule["times"]!.ToJsonString(), (string)schedule["localTimeZoneId"]!)
            .ShouldBe((true, """["Monday","Thursday"]""", """["07:00"]""", "UTC"));
        // Once it is on, asking again only looks.
        Calls.Count(x => x.StartsWith("PATCH")).ShouldBe(1);

        var bare = Guid.NewGuid();
        _tenant.Schedules[bare.ToString()] = new() { ["days"] = new System.Text.Json.Nodes.JsonArray(), ["times"] = new System.Text.Json.Nodes.JsonArray(), ["enabled"] = false };
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(new EnableRefreshSchedule(_workspace.Id, _workspace.Name, bare, "Bare"))))
            .Message.ShouldStartWith("The schedule of Bare has no days or times set");
    }

    /* ------------------------ What Power BI answers ------------------------ */

    [Fact]
    public async Task What_power_bi_answers_becomes_a_sentence_and_only_its_error_code_is_passed_on()
    {
        var refresh = new RefreshModel(_workspace.Id, _workspace.Name, Guid.NewGuid(), "Sales");

        _tenant.FailNext("refreshes$", HttpStatusCode.TooManyRequests, retryAfter: 90);
        var slow = await Should.ThrowAsync<TransientChangeException>(() => Apply(refresh));
        (slow.Message, slow.RetryAfter).ShouldBe(("Power BI asked to slow down.", TimeSpan.FromSeconds(90)));

        _tenant.FailNext("refreshes$", HttpStatusCode.ServiceUnavailable);
        (await Should.ThrowAsync<TransientChangeException>(() => Apply(refresh))).Message.ShouldBe("Power BI did not answer properly (503).");

        _tenant.FailNext("refreshes$", HttpStatusCode.Forbidden, """{"error":{"code":"PowerBINotAuthorizedException","message":"user alex in tenant contoso may not"}}""");
        var forbidden = await Should.ThrowAsync<ChangeFailedException>(() => Apply(refresh));
        forbidden.Message.ShouldBe("The identity PBI-Ops uses is not allowed to do this (403, PowerBINotAuthorizedException).");

        _tenant.FailNext("refreshes$", HttpStatusCode.NotFound);
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(refresh))).Message.ShouldBe("Power BI could not find what this step acts on (404).");

        _tenant.FailNext("refreshes$", HttpStatusCode.Unauthorized);
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(refresh))).Message.ShouldBe("Power BI did not accept the sign-in (401).");
    }

    /* ------------------------------ The guard ------------------------------ */

    [Fact]
    public async Task Nothing_outside_the_scope_is_ever_sent_and_the_refusal_is_on_the_receipt()
    {
        var elsewhere = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "SOMEONE-ELSE") { CapacityId = OtherCapacity });
        var foreign = ItemRef.Existing(elsewhere.Id);

        foreach (var operation in new FleetOperation[]
        {
            new DeleteWorkspace(foreign, elsewhere.Name, 0, 0),
            new GrantAccess(foreign, elsewhere.Name, "me", "Me", PrincipalKind.User, "Admin"),
            new RefreshModel(elsewhere.Id, elsewhere.Name, Guid.NewGuid(), "Sales"),
            new DeleteItem(elsewhere.Id, elsewhere.Name, Guid.NewGuid(), "Sales", CatalogKind.PaginatedReport),
            new DeleteConnection(Guid.NewGuid(), Guid.NewGuid(), "Their connection"),
            new CreateConnection("X", "PostgreSql", Guid.NewGuid(), "their gateway", "a;b", "Basic"),
        })
        {
            var refused = await Should.ThrowAsync<ChangeFailedException>(() => Apply(operation, new ConnectionCredential("u", "p")));
            refused.Message.ShouldStartWith("PBI-Ops's own guard refused this request: That ");
        }

        // A model in an in-scope workspace cannot be pointed at a gateway that is out of scope either.
        var model = Guid.NewGuid();
        _workspace.Datasets[model] = "Sales";
        (await Should.ThrowAsync<ChangeFailedException>(() => Apply(
            new BindToConnection(Home, _workspace.Name, model, "Sales", CatalogKind.SemanticModel, ItemRef.Existing(Guid.NewGuid()), "c", Guid.NewGuid()))))
            .Message.ShouldBe("PBI-Ops's own guard refused this request: That gateway is not in scope.");

        // Only the take-over of the in-scope model got out; nothing that names the foreign workspace or gateways did.
        Calls.ShouldBe([$"POST groups/{_workspace.Id}/datasets/{model}/Default.TakeOver"]);
        _tenant.Workspaces.ShouldContainKey(elsewhere.Id);
        _ledger.Lines.Count(x => x.Outcome == RequestOutcome.Refused).ShouldBe(7);
        _ledger.Lines.Where(x => x.Outcome == RequestOutcome.Refused).ShouldAllBe(x => x.Reason!.EndsWith("is not in scope."));
    }

    [Fact]
    public async Task Every_write_is_on_the_receipt_without_a_token_or_a_name_in_it()
    {
        await Apply(new GrantAccess(Home, _workspace.Name, "person@example.test", "Person", PrincipalKind.User, "Viewer"));
        await Apply(new RevokeAccess(Home, _workspace.Name, "person@example.test", "Person"));

        _ledger.Lines.Select(x => (x.Method, x.Route, x.Outcome, x.Status)).ShouldBe(
        [
            ("POST", "groups/{ws}/users", RequestOutcome.Sent, 200),
            ("DELETE", "groups/{ws}/users/{user}", RequestOutcome.Sent, 200),
        ]);
        _ledger.Lines.ShouldAllBe(x => x.Host == "api.powerbi.com" && !x.Route.Contains("example.test") && !x.Route.Contains(FakeTenant.Token));
    }

    /* ------------------------ Only its own workspaces ------------------------ */

    private (PbiOps.Core.Changes.IFleetWriter Writer, List<(Guid Id, string Name)> Created) OwnOnly(params Guid[] own)
    {
        var created = new List<(Guid, string)>();
        // Through the one public door, with the permit the server hands over when changes are limited to what PBI-Ops made.
        var writer = new WriteAssembly().CreateWriter(
            new FakeCredential(),
            new PbiOps.PowerBi.WritePermit([Capacity], own, [], OnlyOwnWorkspaces: true, (id, name, _) =>
            {
                created.Add((id, name));
                return Task.CompletedTask;
            }),
            _ledger, _releases, _time, _tenant);
        return (writer, created);
    }

    [Fact]
    public async Task When_only_its_own_workspaces_may_be_changed_one_found_under_the_wanted_name_is_never_taken_over()
    {
        // Same name, same capacity. Without the limit this reads as "it is there already" and is carried on with.
        var theirs = _tenant.Add(new FakeTenant.Workspace(Guid.NewGuid(), "ACME-PROD-Birch") { CapacityId = Capacity });
        var (writer, created) = OwnOnly();

        var refused = await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(new CreateWorkspace("ACME-PROD-Birch", Capacity, "capacity"), null, Cancel));

        refused.Message.ShouldBe("A workspace called ACME-PROD-Birch exists already, and PBI-Ops did not create it. It is left alone.");
        Calls.ShouldBe(["GET groups"]);
        created.ShouldBeEmpty();

        // And nothing can be done in it, or in the one that was in the fleet all along: the guard refuses before anything is sent.
        foreach (var workspace in new[] { theirs.Id, _workspace.Id })
        {
            var guarded = await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(
                new GrantAccess(ItemRef.Existing(workspace), "x", "admins-id", "Admins", PrincipalKind.Group, "Admin"), null, Cancel));
            guarded.Message.ShouldStartWith("PBI-Ops's own guard refused this request:");
            await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(new DeleteWorkspace(ItemRef.Existing(workspace), "x", 0, 0), null, Cancel));
        }

        Calls.ShouldBe(["GET groups"]);
        _tenant.Workspaces.Keys.ShouldBe([_workspace.Id, theirs.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task A_new_workspace_is_on_record_before_anything_else_is_done_with_it_so_a_failed_step_can_be_run_again()
    {
        var create = new CreateWorkspace("ACME-PROD-Cedar", Capacity, "capacity");
        var (writer, created) = OwnOnly();
        _tenant.FailNext("AssignToCapacity$", HttpStatusCode.Forbidden);

        await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(create, null, Cancel));

        // It exists, it is not on its capacity yet, and it was reported the moment it was made.
        var (id, name) = created.ShouldHaveSingleItem();
        name.ShouldBe("ACME-PROD-Cedar");
        _tenant.Workspaces[id].CapacityId.ShouldBeNull();

        // The server has it on record now, so the next writer is given it, and running the step again finishes the job.
        var (again, createdAgain) = OwnOnly(id);
        (await again.ApplyAsync(create, null, Cancel)).CreatedId.ShouldBe(id);

        _tenant.Workspaces[id].CapacityId.ShouldBe(Capacity);
        _tenant.Workspaces.Values.Count(x => x.Name == "ACME-PROD-Cedar").ShouldBe(1);
        createdAgain.ShouldBeEmpty();
    }
}
