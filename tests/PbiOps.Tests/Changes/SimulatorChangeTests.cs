using Microsoft.Extensions.Time.Testing;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Simulator;

namespace PbiOps.Tests.Changes;

/// <summary>What a plan does in the simulator has to be there the next time the demo fleet is read.</summary>
public sealed class SimulatorChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Connection = Guid.Parse("99999999-9999-4999-8999-999999999999");
    private static readonly Guid Uat = DemoFleet.Uat.Id;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly MemoryJournal _journal = new();
    private readonly FakeTimeProvider _time = new(Now);

    private SimulatedFleetWriter Writer() => new(_journal, Connection, _time, TimeSpan.Zero);

    private SimulatedFleetReader Reader() => new(cancel => _journal.ReadAsync(Connection, cancel));

    private async Task<List<WorkspaceInfo>> Workspaces()
    {
        using var reader = Reader();
        var list = new List<WorkspaceInfo>();
        await foreach (var workspace in reader.GetWorkspacesAsync([Uat], Cancel)) list.Add(workspace);
        return list;
    }

    [Fact]
    public async Task With_nothing_changed_the_demo_fleet_reads_exactly_as_before()
    {
        var plain = new List<WorkspaceInfo>();
        using (var reader = new SimulatedFleetReader())
        {
            await foreach (var workspace in reader.GetWorkspacesAsync([Uat], Cancel)) plain.Add(workspace);
        }

        (await Workspaces()).Select(x => x.Id).ShouldBe(plain.Select(x => x.Id));
    }

    [Fact]
    public async Task A_new_customer_is_there_on_the_next_read_with_everything_the_plan_gave_it()
    {
        using var writer = Writer();
        var before = await Workspaces();

        var workspaceId = (await writer.ApplyAsync(new CreateWorkspace("UAT_Newco", Uat, "demo-uat"), null, Cancel)).CreatedId!.Value;
        var workspace = ItemRef.Existing(workspaceId);
        await writer.ApplyAsync(new GrantAccess(workspace, "UAT_Newco", "p1", "Reporting Admins", PrincipalKind.Group, "Admin"), null, Cancel);
        var connectionId = (await writer.ApplyAsync(
            new CreateConnection("UAT_Newco-Warehouse", "PostgreSql", DemoFleet.UatGateway.Id, "demo-gateway-uat", "demo-sql.internal;newco_uat", "Basic"),
            null, Cancel)).CreatedId!.Value;
        _time.Advance(TimeSpan.FromMinutes(5));
        var reportId = (await writer.ApplyAsync(
            new PublishItem(workspace, "UAT_Newco", "Sales-Analysis", CatalogKind.PowerBiReport, Guid.NewGuid(), "1.0", false), null, Cancel)).CreatedId!.Value;
        await writer.ApplyAsync(
            new BindToConnection(workspace, "UAT_Newco", null, "Sales-Analysis", CatalogKind.SemanticModel, ItemRef.Existing(connectionId), "UAT_Newco-Warehouse"),
            null, Cancel);

        var after = await Workspaces();
        after.Count.ShouldBe(before.Count + 1);
        var created = after.Single(x => x.Id == workspaceId);
        (created.Name, created.CapacityId, created.State).ShouldBe(("UAT_Newco", Uat, "Active"));
        created.Access.ShouldHaveSingleItem().DisplayName.ShouldBe("Reporting Admins");
        // The interactive report arrived with its semantic model.
        var report = created.Reports.ShouldHaveSingleItem();
        (report.Id, report.Name, report.Kind, report.ModifiedAt).ShouldBe((reportId, "Sales-Analysis", ReportKind.PowerBi, Now.AddMinutes(5)));
        var model = created.SemanticModels.ShouldHaveSingleItem();
        report.SemanticModelId.ShouldBe(model.Id);

        using var reader = Reader();
        (await reader.GetConnectionsAsync(Cancel)).ShouldContain(x => x.Id == connectionId && x.Path == "demo-sql.internal;newco_uat" && x.GatewayId == DemoFleet.UatGateway.Id);
        var source = (await reader.GetModelDatasourcesAsync([workspaceId], Cancel)).ShouldHaveSingleItem();
        (source.SemanticModelId, source.DatasourceId, source.Server, source.Database).ShouldBe((model.Id, connectionId, "demo-sql.internal", "newco_uat"));
        (await reader.GetCapacitiesAsync(Cancel)).Single(x => x.Id == Uat).WorkspaceCount.ShouldBe(before.Count + 1);
    }

    [Fact]
    public async Task Doing_the_same_thing_twice_leaves_the_fleet_as_doing_it_once()
    {
        using var writer = Writer();
        var create = new CreateWorkspace("UAT_Newco", Uat, "demo-uat");
        var connect = new CreateConnection("UAT_Newco-Pg", "PostgreSql", DemoFleet.UatGateway.Id, "g", "h;d", "Basic");

        var first = await writer.ApplyAsync(create, null, Cancel);
        var again = await writer.ApplyAsync(create with { WorkspaceName = "uat_newco" }, null, Cancel);
        var connection = await writer.ApplyAsync(connect, null, Cancel);
        (await writer.ApplyAsync(connect, null, Cancel)).CreatedId.ShouldBe(connection.CreatedId);
        var publish = new PublishItem(ItemRef.Existing(first.CreatedId!.Value), "UAT_Newco", "Standard-Sales-Summary", CatalogKind.PaginatedReport, Guid.NewGuid(), "1", false);
        var report = await writer.ApplyAsync(publish, null, Cancel);
        (await writer.ApplyAsync(publish, null, Cancel)).CreatedId.ShouldBe(report.CreatedId);

        again.CreatedId.ShouldBe(first.CreatedId);
        var created = (await Workspaces()).Where(x => x.Name.Equals("UAT_Newco", StringComparison.OrdinalIgnoreCase)).ShouldHaveSingleItem();
        created.Reports.ShouldHaveSingleItem();
        using var reader = Reader();
        (await reader.GetConnectionsAsync(Cancel)).Count(x => x.Name == "UAT_Newco-Pg").ShouldBe(1);

        // Deleting what is gone already is fine too.
        var delete = new DeleteWorkspace(ItemRef.Existing(first.CreatedId!.Value), "UAT_Newco", 1, 0);
        await writer.ApplyAsync(delete, null, Cancel);
        await writer.ApplyAsync(delete, null, Cancel);
        await writer.ApplyAsync(new DeleteConnection(connection.CreatedId!.Value, null, "UAT_Newco-Pg"), null, Cancel);
        await writer.ApplyAsync(new DeleteConnection(connection.CreatedId!.Value, null, "UAT_Newco-Pg"), null, Cancel);
        (await Workspaces()).ShouldNotContain(x => x.Id == first.CreatedId);
    }

    [Fact]
    public async Task Removing_a_customer_takes_its_workspace_models_and_connections_out_of_the_next_read()
    {
        var target = (await Workspaces()).First(x => x.SemanticModels.Count > 0);
        using var writer = Writer();
        using (var before = Reader())
        {
            (await before.GetModelDatasourcesAsync([target.Id], Cancel)).ShouldNotBeEmpty();
        }

        await writer.ApplyAsync(new DeleteWorkspace(ItemRef.Existing(target.Id), target.Name, target.Reports.Count, target.SemanticModels.Count), null, Cancel);

        (await Workspaces()).ShouldNotContain(x => x.Id == target.Id);
        using var reader = Reader();
        (await reader.GetModelDatasourcesAsync([target.Id], Cancel)).ShouldBeEmpty();
        var gone = target.SemanticModels.Select(x => x.Id).ToHashSet();
        (await reader.GetRefreshStatesAsync([Uat], Cancel)).ShouldNotContain(x => gone.Contains(x.SemanticModelId));
    }

    [Fact]
    public async Task A_refresh_and_a_schedule_switched_on_show_in_the_refresh_state()
    {
        var states = DemoFleet.RefreshStates(DemoFleet.Production.Id).ToList();
        var failed = states.First(x => x.LastStatus == "Failed");
        var off = states.First(x => x.ScheduleEnabled == false);
        var workspaces = DemoFleet.Workspaces(DemoFleet.Production.Id).ToList();
        WorkspaceInfo Of(Guid modelId) => workspaces.First(x => x.SemanticModels.Any(m => m.Id == modelId));
        using var writer = Writer();

        await writer.ApplyAsync(new RefreshModel(Of(failed.SemanticModelId).Id, "w", failed.SemanticModelId, "m"), null, Cancel);
        await writer.ApplyAsync(new EnableRefreshSchedule(Of(off.SemanticModelId).Id, "w", off.SemanticModelId, "m"), null, Cancel);

        using var reader = Reader();
        var after = (await reader.GetRefreshStatesAsync([DemoFleet.Production.Id], Cancel)).ToDictionary(x => x.SemanticModelId);
        (after[failed.SemanticModelId].LastStatus, after[failed.SemanticModelId].LastStartedAt).ShouldBe(("Completed", Now));
        after[off.SemanticModelId].ScheduleEnabled.ShouldBe(true);
        after[off.SemanticModelId].LastStatus.ShouldBe(off.LastStatus);
        after.Count.ShouldBe(states.Count);
    }

    [Fact]
    public async Task What_cannot_be_done_fails_with_a_sentence_and_is_not_written_down()
    {
        using var writer = Writer();
        var nowhere = ItemRef.Existing(Guid.NewGuid());

        (await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(
            new GrantAccess(nowhere, "UAT_Ghost", "p", "Someone", PrincipalKind.User, "Viewer"), null, Cancel)))
            .Message.ShouldBe("Workspace UAT_Ghost does not exist.");
        await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(new CreateWorkspace("X", Guid.NewGuid(), "elsewhere"), null, Cancel));
        (await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(
            new CreateConnection("UAT_X-Pg", "PostgreSql", null, null, null, null), null, Cancel))).Message.ShouldContain("nowhere to point");
        (await Should.ThrowAsync<ChangeFailedException>(() => writer.ApplyAsync(
            new CreateConnection("UAT_X-Pg", "PostgreSql", null, null, "demo-sql.internal;<database>", null), null, Cancel)))
            .Message.ShouldBe("Where connection UAT_X-Pg points still has a blank: <database>.");

        _journal.Entries.ShouldBeEmpty();
    }
}
