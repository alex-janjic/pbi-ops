using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Connections;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Fleet;
using PbiOps.Core.Usage;
using PbiOps.Data;
using PbiOps.Data.Sync;
using PbiOps.Simulator;

namespace PbiOps.Tests.Sync;

[Collection(PostgresCollection.Name)]
public sealed class EstateImporterTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly List<WorkspaceInfo> Uat = [.. DemoFleet.Workspaces(DemoFleet.Uat.Id)];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static int _imports;

    /// <summary>A source whose contents the test decides, and which can break half-way.</summary>
    private sealed class ScriptedReader(
        IEnumerable<WorkspaceInfo> workspaces, int? failAfter = null, EstateScan? scan = null,
        Func<Guid, IReadOnlyList<SubscriptionInfo>>? subscriptions = null) : IFleetReader
    {
        public List<IReadOnlyCollection<Guid>> AskedFor { get; } = [];

        public List<Guid> PeopleAsked { get; } = [];

        public void Dispose() { }

        public Task<IReadOnlyList<CapabilityResult>> CheckAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CapacityInfo>> GetCapacitiesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<GatewayInfo>> GetGatewaysAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GatewayInfo>>([]);

        public Task<IReadOnlyList<DataConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DataConnectionInfo>>([]);

        public Task<EstateScan> ScanAsync(IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken) =>
            Task.FromResult(scan ?? EstateScan.Empty);

        public Task<IReadOnlyList<RefreshInfo>> GetRefreshStatesAsync(IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RefreshInfo>>([]);

        public Task<IReadOnlyList<ReportViews>> GetReportViewsAsync(DateOnly day, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReportViews>>([]);

        public Task<byte[]> GetReportDefinitionAsync(Guid workspaceId, Guid reportId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<SubscriptionInfo>> GetSubscriptionsAsync(Guid personId, CancellationToken cancellationToken)
        {
            PeopleAsked.Add(personId);
            return Task.FromResult(subscriptions?.Invoke(personId) ?? []);
        }

        public async IAsyncEnumerable<WorkspaceInfo> GetWorkspacesAsync(
            IReadOnlyCollection<Guid> capacityIds,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            AskedFor.Add(capacityIds);
            var sent = 0;
            foreach (var workspace in workspaces.Where(x => capacityIds.Contains(x.CapacityId)))
            {
                if (sent++ == failAfter) throw new HttpRequestException("connection reset");
                await Task.Yield();
                yield return workspace;
            }
        }
    }

    /// <summary>The demo fleet, with chosen parts of it broken.</summary>
    private sealed class Flaky(
        bool lineage = false, bool connections = false, bool refresh = false, Func<DateOnly, Exception?>? usage = null,
        Func<Guid, Exception?>? subscriptions = null,
        Func<IReadOnlyList<RefreshInfo>, IReadOnlyList<RefreshInfo>>? refreshes = null,
        Func<IReadOnlyList<ModelDatasourceInfo>, IReadOnlyList<ModelDatasourceInfo>>? datasources = null) : IFleetReader
    {
        private readonly SimulatedFleetReader _inner = new();

        public void Dispose() { }

        public Task<IReadOnlyList<CapabilityResult>> CheckAsync(CancellationToken cancellationToken) => _inner.CheckAsync(cancellationToken);

        public Task<IReadOnlyList<CapacityInfo>> GetCapacitiesAsync(CancellationToken cancellationToken) => _inner.GetCapacitiesAsync(cancellationToken);

        public IAsyncEnumerable<WorkspaceInfo> GetWorkspacesAsync(IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken) =>
            _inner.GetWorkspacesAsync(capacityIds, cancellationToken);

        public Task<IReadOnlyList<GatewayInfo>> GetGatewaysAsync(CancellationToken cancellationToken) =>
            connections ? throw new HttpRequestException("gateways down") : _inner.GetGatewaysAsync(cancellationToken);

        public Task<IReadOnlyList<DataConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken) => _inner.GetConnectionsAsync(cancellationToken);

        public async Task<EstateScan> ScanAsync(IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
        {
            if (lineage) throw new HttpRequestException("scanner down");
            var scan = await _inner.ScanAsync(workspaceIds, cancellationToken);
            return datasources is null ? scan : scan with { Datasources = datasources(scan.Datasources) };
        }

        public Task<IReadOnlyList<RefreshInfo>> GetRefreshStatesAsync(IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken) =>
            refresh ? throw new HttpRequestException("refreshables down") : Change(_inner.GetRefreshStatesAsync(capacityIds, cancellationToken), refreshes);

        public List<DateOnly> DaysAsked { get; } = [];

        public Task<IReadOnlyList<ReportViews>> GetReportViewsAsync(DateOnly day, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
        {
            DaysAsked.Add(day);
            return usage?.Invoke(day) is { } failure ? throw failure : _inner.GetReportViewsAsync(day, workspaceIds, cancellationToken);
        }

        public Task<byte[]> GetReportDefinitionAsync(Guid workspaceId, Guid reportId, CancellationToken cancellationToken) =>
            _inner.GetReportDefinitionAsync(workspaceId, reportId, cancellationToken);

        public List<Guid> PeopleAsked { get; } = [];

        public Task<IReadOnlyList<SubscriptionInfo>> GetSubscriptionsAsync(Guid personId, CancellationToken cancellationToken)
        {
            PeopleAsked.Add(personId);
            return subscriptions?.Invoke(personId) is { } failure ? throw failure : _inner.GetSubscriptionsAsync(personId, cancellationToken);
        }

        private static async Task<IReadOnlyList<T>> Change<T>(Task<IReadOnlyList<T>> read, Func<IReadOnlyList<T>, IReadOnlyList<T>>? change) =>
            change is null ? await read : change(await read);
    }

    private static async Task<Guid> ConnectAsync(FleetServerFactory factory, params CapacityInfo[] scope)
    {
        await using var services = factory.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = Connection.CreateSimulator(Now);
        connection.SetScope(scope);
        db.Connections.Add(connection);
        await db.SaveChangesAsync(Cancel);
        return connection.Id;
    }

    private static async Task<SyncRun> ImportAsync(FleetServerFactory factory, Guid connectionId, IFleetReader reader, bool expectFailure = false)
    {
        await using var services = factory.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<FleetDbContext>();
        // Each import starts a little after the one before, as imports do: "the last import" must be one.
        var run = SyncRun.Start(connectionId, Now.AddMinutes(Interlocked.Increment(ref _imports)));
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(Cancel);
        db.ChangeTracker.Clear();

        var import = () => services.ServiceProvider.GetRequiredService<EstateImporter>().RunAsync(run.Id, _ => reader, Cancel);
        if (expectFailure) await import.ShouldThrowAsync<HttpRequestException>();
        else await import();

        db.ChangeTracker.Clear();
        return await db.SyncRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id, Cancel);
    }

    private static async Task<T> QueryServices<T>(FleetServerFactory factory, Func<IServiceProvider, Task<T>> query)
    {
        await using var services = factory.Services.CreateAsyncScope();
        return await query(services.ServiceProvider);
    }

    private static async Task<T> Query<T>(FleetServerFactory factory, Func<FleetDbContext, Task<T>> query)
    {
        await using var services = factory.Services.CreateAsyncScope();
        return await query(services.ServiceProvider.GetRequiredService<FleetDbContext>());
    }

    [Fact]
    public async Task An_import_stores_exactly_what_the_source_holds()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var run = await ImportAsync(factory, connection, new SimulatedFleetReader());

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Workspaces.ShouldBe(Uat.Count);
        run.Reports.ShouldBe(Uat.Sum(x => x.Reports.Count));
        run.SemanticModels.ShouldBe(Uat.Sum(x => x.SemanticModels.Count));
        run.Removed.ShouldBe(0);
        run.FinishedAt.ShouldNotBeNull();

        (await Query(factory, db => db.Workspaces.CountAsync(Cancel))).ShouldBe(Uat.Count);
        (await Query(factory, db => db.Reports.CountAsync(Cancel))).ShouldBe(run.Reports);
        (await Query(factory, db => db.SemanticModels.CountAsync(Cancel))).ShouldBe(run.SemanticModels);
        (await Query(factory, db => db.WorkspaceAccess.CountAsync(Cancel))).ShouldBe(Uat.Sum(x => x.Access.Count));

        var sample = Uat.First(x => x.Reports.Count > 0);
        var stored = await Query(factory, db => db.Reports.Where(x => x.WorkspaceId == sample.Id).OrderBy(x => x.Id).ToListAsync(Cancel));
        stored.Select(x => (x.Id, x.Name, x.Kind, x.SemanticModelId))
            .ShouldBe(sample.Reports.OrderBy(x => x.Id).Select(x => (x.Id, x.Name, x.Kind, x.SemanticModelId)));
    }

    [Fact]
    public async Task Only_capacities_in_scope_are_asked_for_and_stored()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var everything = new ScriptedReader(Uat.Concat(DemoFleet.Workspaces(DemoFleet.Production.Id).Take(10)));

        await ImportAsync(factory, connection, everything);

        everything.AskedFor.ShouldHaveSingleItem().ShouldBe([DemoFleet.Uat.Id]);
        (await Query(factory, db => db.Workspaces.Select(x => x.CapacityId).Distinct().ToListAsync(Cancel))).ShouldBe([DemoFleet.Uat.Id]);
    }

    [Fact]
    public async Task Importing_twice_changes_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var first = await ImportAsync(factory, connection, new SimulatedFleetReader());
        var before = await Query(factory, db => db.Reports.OrderBy(x => x.Id).Select(x => new { x.Id, x.Name, x.WorkspaceId }).ToListAsync(Cancel));
        var second = await ImportAsync(factory, connection, new SimulatedFleetReader());
        var after = await Query(factory, db => db.Reports.OrderBy(x => x.Id).Select(x => new { x.Id, x.Name, x.WorkspaceId }).ToListAsync(Cancel));

        after.ShouldBe(before);
        second.Removed.ShouldBe(0);
        (second.Workspaces, second.Reports, second.SemanticModels).ShouldBe((first.Workspaces, first.Reports, first.SemanticModels));
        (await Query(factory, db => db.Workspaces.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(0);
        (await Query(factory, db => db.Workspaces.CountAsync(x => x.FirstSeenRunId == first.Id && x.LastSeenRunId == second.Id, Cancel)))
            .ShouldBe(Uat.Count);
    }

    [Fact]
    public async Task What_disappears_is_marked_removed_and_kept_and_comes_back_if_it_returns()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var full = Uat.Take(6).ToList();
        var goneWorkspace = full[5];
        var trimmed = full[0] with { Reports = [.. full[0].Reports.Skip(3)] };

        await ImportAsync(factory, connection, new ScriptedReader(full));
        var second = await ImportAsync(factory, connection, new ScriptedReader([trimmed, .. full.Skip(1).Take(4)]));

        // Three reports from the trimmed workspace, plus the vanished workspace with everything in it.
        second.Removed.ShouldBe(3 + 1 + goneWorkspace.Reports.Count + goneWorkspace.SemanticModels.Count);
        (await Query(factory, db => db.Workspaces.CountAsync(Cancel))).ShouldBe(6, "nothing is deleted");
        (await Query(factory, db => db.Workspaces.SingleAsync(x => x.Id == goneWorkspace.Id, Cancel))).RemovedAt.ShouldNotBeNull();
        (await Query(factory, db => db.Reports.CountAsync(x => x.WorkspaceId == full[0].Id && x.RemovedAt != null, Cancel))).ShouldBe(3);

        var third = await ImportAsync(factory, connection, new ScriptedReader(full));

        third.Removed.ShouldBe(0);
        (await Query(factory, db => db.Workspaces.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(0);
        (await Query(factory, db => db.Reports.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(0);
    }

    [Fact]
    public async Task A_failed_import_says_so_keeps_what_it_read_and_removes_nothing()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await ImportAsync(factory, connection, new SimulatedFleetReader());

        // The second import breaks after 30 workspaces: 67 were not seen, and none of them may look deleted.
        var failed = await ImportAsync(factory, connection, new ScriptedReader(Uat, failAfter: 30), expectFailure: true);

        failed.Status.ShouldBe(SyncStatus.Failed);
        failed.Error!.ShouldContain("Nothing was removed");
        failed.Error!.ShouldNotContain("connection reset", Case.Insensitive, "raw errors stay in the server log");
        failed.FinishedAt.ShouldNotBeNull();
        failed.Workspaces.ShouldBe(25, "one full batch was written before the failure");
        (await Query(factory, db => db.Workspaces.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(0);
        (await Query(factory, db => db.Reports.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(0);
        (await Query(factory, db => db.Workspaces.CountAsync(Cancel))).ShouldBe(Uat.Count);
    }

    [Fact]
    public async Task When_the_workspace_list_stops_saying_who_has_access_the_scan_says_it_and_its_word_counts()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var (first, second) = (Uat[0], Uat[1]);
        var guest = new WorkspaceAccessInfo("guest-1", "Guest", PrincipalKind.User, "Viewer");
        Task<List<string>> Stored(Guid workspaceId) =>
            Query(factory, db => db.WorkspaceAccess.Where(x => x.WorkspaceId == workspaceId).Select(x => x.PrincipalId).Order().ToListAsync(Cancel));

        // As Microsoft has announced: the list still names the workspaces and says nothing about who is on them.
        WorkspaceInfo Silent(WorkspaceInfo workspace) => workspace with { Access = [], AccessKnown = false };
        var scan = new EstateScan([], new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>>
        {
            [first.Id] = [.. first.Access, guest],
            // The scan speaks of this one and lists nobody: that is an answer, and it is taken as one.
            [second.Id] = [],
        });

        var run = await ImportAsync(factory, connection, new ScriptedReader([Silent(first), Silent(second)], scan: scan));

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Single(x => x.Name == SyncSteps.Access).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Succeeded), x => x.Count.ShouldBe(first.Access.Count + 1),
            x => x.Detail.ShouldBe("Read from the metadata scan."));
        (await Stored(first.Id)).ShouldBe([.. first.Access.Select(x => x.PrincipalId).Append("guest-1").Order()]);
        (await Stored(second.Id)).ShouldBeEmpty();

        // Where both speak, the scan is the one believed: the guest it no longer lists is gone, whatever the list says.
        var both = await ImportAsync(factory, connection, new ScriptedReader(
            [first with { Access = [.. first.Access, guest] }, Silent(second)],
            scan: new EstateScan([], new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>> { [first.Id] = first.Access })));
        (await Stored(first.Id)).ShouldBe([.. first.Access.Select(x => x.PrincipalId).Order()]);
        both.Steps.Single(x => x.Name == SyncSteps.Access).Detail.ShouldBe(
            "Read from the metadata scan. For 1 workspace neither said anything, so what was stored is kept.");

        // The step says which source it read from, workspace by workspace, so the day one of them goes quiet shows.
        var mixed = await ImportAsync(factory, connection, new ScriptedReader(
            [first, second],
            scan: new EstateScan([], new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>> { [first.Id] = first.Access })));
        mixed.Steps.Single(x => x.Name == SyncSteps.Access).Detail.ShouldBe(
            "Read from the metadata scan for 1 workspace and with the workspace list for 1.");
    }

    [Fact]
    public async Task When_no_source_says_who_has_access_what_was_stored_is_kept_and_the_import_says_so()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var workspace = Uat[0];
        await ImportAsync(factory, connection, new ScriptedReader([workspace]));
        var before = await Query(factory, db => db.WorkspaceAccess.CountAsync(x => x.WorkspaceId == workspace.Id, Cancel));
        before.ShouldBe(workspace.Access.Count);

        // The list is silent and the scan speaks of no workspace. Nobody is taken to have lost their access.
        var run = await ImportAsync(factory, connection, new ScriptedReader([workspace with { Access = [], AccessKnown = false }]));

        (await Query(factory, db => db.WorkspaceAccess.CountAsync(x => x.WorkspaceId == workspace.Id, Cancel))).ShouldBe(before);
        run.Status.ShouldBe(SyncStatus.PartlySucceeded);
        var access = run.Steps.Single(x => x.Name == SyncSteps.Access);
        (access.Status, access.Count).ShouldBe((StepStatus.Failed, 0));
        access.Detail.ShouldBe(
            "Microsoft said who has access for no workspace, neither with the workspace list nor in the metadata scan. What was stored before is kept.");

        // When the scan fails outright, the list alone still counts where it speaks.
        var listed = await ImportAsync(factory, connection, new Flaky(lineage: true));
        listed.Steps.Select(x => (x.Name, x.Status)).Take(3).ShouldBe([
            (SyncSteps.Inventory, StepStatus.Succeeded), (SyncSteps.Lineage, StepStatus.Failed), (SyncSteps.Access, StepStatus.Succeeded)]);
        listed.Steps.Single(x => x.Name == SyncSteps.Access).Detail.ShouldBe(
            "Read with the workspace list. The metadata scan did not say who has access.");
    }

    [Fact]
    public async Task Access_is_replaced_not_accumulated()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var workspace = Uat[0];
        var guest = new WorkspaceAccessInfo("guest-1", "Guest", PrincipalKind.User, "Viewer");

        await ImportAsync(factory, connection, new ScriptedReader([workspace with { Access = [.. workspace.Access, guest] }]));
        (await Query(factory, db => db.WorkspaceAccess.CountAsync(x => x.WorkspaceId == workspace.Id, Cancel))).ShouldBe(workspace.Access.Count + 1);

        await ImportAsync(factory, connection, new ScriptedReader([workspace]));

        var now = await Query(factory, db => db.WorkspaceAccess.Where(x => x.WorkspaceId == workspace.Id).Select(x => x.PrincipalId).ToListAsync(Cancel));
        now.Order().ShouldBe(workspace.Access.Select(x => x.PrincipalId).Order());
    }

    /* ------------------------ Lineage, connections and refresh ------------------------ */

    [Fact]
    public async Task A_full_import_stores_lineage_refresh_and_only_the_gateways_in_use()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var run = await ImportAsync(factory, connection, new SimulatedFleetReader());

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Select(x => (x.Name, x.Status)).ShouldBe([
            (SyncSteps.Inventory, StepStatus.Succeeded), (SyncSteps.Lineage, StepStatus.Succeeded), (SyncSteps.Access, StepStatus.Succeeded),
            (SyncSteps.Connections, StepStatus.Succeeded), (SyncSteps.Refresh, StepStatus.Succeeded), (SyncSteps.Usage, StepStatus.Succeeded),
            (SyncSteps.Subscriptions, StepStatus.Succeeded)]);
        // Access is counted by how many grants were read, across the workspaces in scope.
        run.Steps.Single(x => x.Name == SyncSteps.Access).Count.ShouldBe(Uat.Sum(x => x.Access.Count));

        var models = Uat.SelectMany(x => x.SemanticModels).ToList();
        (await Query(factory, db => db.ModelDatasources.CountAsync(Cancel))).ShouldBe(models.Count);
        run.Steps.Single(x => x.Name == SyncSteps.Lineage).Count.ShouldBe(models.Count);

        // The source lists three gateways and every connection in the tenant. Only what this capacity uses is kept.
        (await Query(factory, db => db.Gateways.Select(x => x.Name).ToListAsync(Cancel))).ShouldBe(["demo-gateway-uat"]);
        var expected = DemoFleet.Connections(DemoFleet.Uat.Id).ToList();
        var stored = await Query(factory, db => db.DataConnections.Select(x => x.Name).ToListAsync(Cancel));
        stored.Order().ShouldBe(expected.Select(x => x.Name).Order());
        stored.ShouldNotContain(x => x.StartsWith("other-team") || x.StartsWith("PROD_"));

        var refreshable = models.Count(x => x.IsRefreshable);
        run.Steps.Single(x => x.Name == SyncSteps.Refresh).Count.ShouldBe(refreshable);
        (await Query(factory, db => db.SemanticModels.CountAsync(x => x.LastRefreshStatus != null, Cancel))).ShouldBe(refreshable);
        (await Query(factory, db => db.SemanticModels.CountAsync(x => x.LastRefreshStatus == "Failed", Cancel)))
            .ShouldBe(DemoFleet.RefreshStates(DemoFleet.Uat.Id).Count(x => x.LastStatus == "Failed"));
    }

    [Fact]
    public async Task No_secret_is_ever_stored_for_a_connection()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await ImportAsync(factory, connection, new SimulatedFleetReader());

        var columns = await Query(factory, db => db.Database
            .SqlQueryRaw<string>("select column_name as \"Value\" from information_schema.columns where table_name = 'data_connection'").ToListAsync(Cancel));

        columns.ShouldNotContain(x => x.Contains("password") || x.Contains("secret") || x.Contains("token") || x.Contains("key"));
        columns.ShouldContain("credential_type");
    }

    [Fact]
    public async Task When_lineage_fails_the_import_says_which_part_failed_and_keeps_what_it_had()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await ImportAsync(factory, connection, new SimulatedFleetReader());
        var before = await Query(factory, async db => (
            Lineage: await db.ModelDatasources.CountAsync(Cancel),
            Connections: await db.DataConnections.CountAsync(x => x.RemovedAt == null, Cancel)));

        var run = await ImportAsync(factory, connection, new Flaky(lineage: true));

        run.Status.ShouldBe(SyncStatus.PartlySucceeded);
        run.Error.ShouldBeNull();
        var steps = run.Steps.ToDictionary(x => x.Name);
        steps[SyncSteps.Inventory].Status.ShouldBe(StepStatus.Succeeded);
        steps[SyncSteps.Lineage].Status.ShouldBe(StepStatus.Failed);
        steps[SyncSteps.Lineage].Detail!.ShouldNotContain("scanner down", Case.Insensitive);
        steps[SyncSteps.Connections].Status.ShouldBe(StepStatus.Skipped);
        steps[SyncSteps.Refresh].Status.ShouldBe(StepStatus.Succeeded);

        // What the earlier import stored is still there, and nothing looks removed.
        (await Query(factory, db => db.ModelDatasources.CountAsync(Cancel))).ShouldBe(before.Lineage);
        (await Query(factory, db => db.DataConnections.CountAsync(x => x.RemovedAt == null, Cancel))).ShouldBe(before.Connections);
    }

    [Theory]
    [InlineData(false, true, false, SyncSteps.Connections)]
    [InlineData(false, false, true, SyncSteps.Refresh)]
    public async Task One_failing_step_does_not_stop_the_others(bool lineage, bool connections, bool refresh, string failing)
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var run = await ImportAsync(factory, connection, new Flaky(lineage, connections, refresh));

        run.Status.ShouldBe(SyncStatus.PartlySucceeded);
        run.Steps.Where(x => x.Status != StepStatus.Succeeded).Select(x => x.Name).ShouldBe([failing]);
        (await Query(factory, db => db.Workspaces.CountAsync(Cancel))).ShouldBe(Uat.Count);
        (await Query(factory, db => db.ModelDatasources.AnyAsync(Cancel))).ShouldBeTrue();
    }

    [Fact]
    public async Task A_connection_that_disappears_is_marked_removed_by_the_next_good_import()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await ImportAsync(factory, connection, new SimulatedFleetReader());
        await Query(factory, db => db.Database.ExecuteSqlRawAsync(
            "insert into data_connection (id, connection_id, gateway_id, name, type, last_seen_run_id) select gen_random_uuid(), connection_id, gateway_id, 'gone-since', type, last_seen_run_id from data_connection limit 1", Cancel));

        await ImportAsync(factory, connection, new SimulatedFleetReader());

        var gone = await Query(factory, db => db.DataConnections.SingleAsync(x => x.Name == "gone-since", Cancel));
        gone.RemovedAt.ShouldNotBeNull();
        (await Query(factory, db => db.DataConnections.CountAsync(x => x.RemovedAt != null, Cancel))).ShouldBe(1);
    }

    [Fact]
    public async Task A_dismissed_finding_that_goes_away_is_forgotten_so_it_is_shown_again_if_it_returns()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var admins = new WorkspaceAccessInfo("g-admins", "Fleet Admins", PrincipalKind.Group, "Admin");
        var guest = new WorkspaceAccessInfo("u-guest", "Pat Example", PrincipalKind.User, "Member");
        List<WorkspaceInfo> usual = [.. Enumerable.Range(1, 3).Select(x => new WorkspaceInfo(Guid.NewGuid(), DemoFleet.Uat.Id, $"Workspace {x}", "Active", [], [], [admins]))];
        List<WorkspaceInfo> withGuest = [usual[0], usual[1], usual[2] with { Access = [admins, guest] }];

        Task<FindingsSnapshot> Findings() => QueryServices(factory, x => x.GetRequiredService<FindingsReader>().ReadAsync(Cancel));

        await ImportAsync(factory, connection, new ScriptedReader(withGuest));
        var finding = (await Findings()).All.ShouldHaveSingleItem();
        (finding.Rule, finding.SubjectName).ShouldBe((FindingRules.AccessDiffers, "Workspace 3"));
        await Query(factory, async db =>
        {
            db.FindingDismissals.Add(FindingDismissal.Create(connection, finding.Key, Now));
            return await db.SaveChangesAsync(Cancel);
        });

        // While the finding is still there, importing again keeps it dismissed.
        await ImportAsync(factory, connection, new ScriptedReader(withGuest));
        var still = await Findings();
        (still.All.Count, still.Open.Count(), still.Dismissed.Keys.Single()).ShouldBe((1, 0, finding.Key));

        // The guest is removed: the finding is gone, and so is its dismissal.
        await ImportAsync(factory, connection, new ScriptedReader(usual));
        (await Findings()).All.ShouldBeEmpty();
        (await Query(factory, db => db.FindingDismissals.CountAsync(Cancel))).ShouldBe(0);

        // The guest comes back: it is shown again, not silently hidden by the old dismissal.
        await ImportAsync(factory, connection, new ScriptedReader(withGuest));
        (await Findings()).Open.ShouldHaveSingleItem().Key.ShouldBe(finding.Key);
    }

    [Fact]
    public async Task A_failed_refresh_is_found_even_when_the_source_flags_the_model_as_not_refreshable()
    {
        // Seen on a real tenant: the "refreshable" flag was false for exactly the models with a working
        // schedule. The refresh record is what counts.
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var flaggedOff = Uat.SelectMany(x => x.SemanticModels).First(x => !x.IsRefreshable);
        var reader = new Flaky(refreshes: states => [.. states, new RefreshInfo(flaggedOff.Id, "Failed", Now, Now, false)]);

        await ImportAsync(factory, connection, reader);
        var findings = (await QueryServices(factory, x => x.GetRequiredService<FindingsReader>().ReadAsync(Cancel))).All;

        findings.ShouldContain(x => x.Rule == FindingRules.RefreshFailed && x.SubjectId == flaggedOff.Id.ToString());
        findings.ShouldContain(x => x.Rule == FindingRules.ScheduleOff && x.SubjectId == flaggedOff.Id.ToString());
    }

    [Fact]
    public async Task Models_on_a_gateway_that_cannot_be_seen_are_one_finding_about_that_gateway()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var elsewhere = Guid.NewGuid();
        var moved = Uat.Take(3).SelectMany(x => x.SemanticModels).Select(x => x.Id).ToHashSet();
        var reader = new Flaky(datasources: sources =>
            [.. sources.Select(x => moved.Contains(x.SemanticModelId) ? x with { DatasourceId = Guid.NewGuid(), GatewayId = elsewhere } : x)]);

        await ImportAsync(factory, connection, reader);
        var findings = (await QueryServices(factory, x => x.GetRequiredService<FindingsReader>().ReadAsync(Cancel))).All;

        var finding = findings.Where(x => x.Rule == FindingRules.UnseenGateway).ShouldHaveSingleItem();
        (finding.SubjectType, finding.SubjectId).ShouldBe(("gateway", elsewhere.ToString()));
        finding.Text.ShouldStartWith($"{moved.Count} semantic models of ");
        // Nothing on that gateway is also listed one by one.
        (await Query(factory, db => db.Gateways.CountAsync(x => x.Id == elsewhere, Cancel))).ShouldBe(0);
    }

    [Fact]
    public async Task When_an_import_fails_or_a_part_of_it_does_the_findings_say_so()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        Task<FindingsSnapshot> Findings() => QueryServices(factory, x => x.GetRequiredService<FindingsReader>().ReadAsync(Cancel));

        await ImportAsync(factory, connection, new Flaky(lineage: true, refresh: true));
        var partly = (await Findings()).All;
        partly.Where(x => x.Rule == FindingRules.ImportStepFailed).Select(x => x.SubjectId)
            .ShouldBe([SyncSteps.Lineage, SyncSteps.Connections, SyncSteps.Refresh], ignoreOrder: true);
        partly.ShouldContain(x => x.Rule == FindingRules.RefreshUnknown);

        await ImportAsync(factory, connection, new SimulatedFleetReader());
        (await Findings()).All.ShouldNotContain(x => x.Rule == FindingRules.ImportStepFailed || x.Rule == FindingRules.RefreshUnknown);

        await ImportAsync(factory, connection, new ScriptedReader(Uat, failAfter: 3), expectFailure: true);
        var failed = (await Findings()).All.Where(x => x.Rule == FindingRules.ImportStepFailed).ShouldHaveSingleItem();
        (failed.SubjectId, failed.SubjectType).ShouldBe(("import", "fleet"));
        failed.Text.ShouldStartWith("The last import failed, so what is shown may be out of date.");
    }

    [Fact]
    public async Task Only_one_import_can_run_at_a_time()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var start = () => Query(factory, async db =>
        {
            db.SyncRuns.Add(SyncRun.Start(connection, Now));
            await db.SaveChangesAsync(Cancel);
            return 0;
        });

        await start();
        (await start.ShouldThrowAsync<DbUpdateException>()).InnerException.ShouldBeOfType<Npgsql.PostgresException>()
            .ConstraintName.ShouldBe("ux_sync_run_single_running");
    }

    [Fact]
    public async Task Disconnecting_forgets_everything_that_was_imported()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await ImportAsync(factory, connection, new ScriptedReader(Uat.Take(5)));

        await Query(factory, db => db.Connections.ExecuteDeleteAsync(Cancel));

        (await Query(factory, db => db.Workspaces.CountAsync(Cancel))).ShouldBe(0);
        (await Query(factory, db => db.Reports.CountAsync(Cancel))).ShouldBe(0);
        (await Query(factory, db => db.SyncRuns.CountAsync(Cancel))).ShouldBe(0);
    }

    /* ------------------------------------ Usage ------------------------------------ */

    private static IReadOnlyList<DateOnly> Readable() => UsagePeriod.ToRead(TimeProvider.System.GetUtcNow(), new HashSet<DateOnly>());

    [Fact]
    public async Task Every_readable_day_of_the_activity_log_is_read_once_and_kept_as_counts()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var days = Readable();

        var first = new Flaky();
        var run = await ImportAsync(factory, connection, first);

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Single(x => x.Name == SyncSteps.Usage).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Succeeded), x => x.Count.ShouldBe(days.Count), x => x.Detail.ShouldBeNull());
        first.DaysAsked.ShouldBe(days);

        var expected = days.SelectMany(day => Uat.SelectMany(w => DemoFleet.Views(w, day))).ToList();
        var stored = await Query(factory, db => db.ReportUsage.ToListAsync(Cancel));
        stored.Sum(x => x.Views).ShouldBe(expected.Sum(x => x.Views));
        stored.Count.ShouldBe(expected.Count);
        stored.ShouldAllBe(x => x.Viewers >= 1 && x.Viewers <= x.Views && x.Embeds == 0 && x.Exports == 0);
        (await Query(factory, db => db.UsageDays.Select(x => x.Day).OrderBy(x => x).ToListAsync(Cancel))).ShouldBe(days);

        // The next import has nothing left to read, and asks for nothing.
        var second = new Flaky();
        var again = await ImportAsync(factory, connection, second);
        again.Steps.Single(x => x.Name == SyncSteps.Usage).Count.ShouldBe(0);
        second.DaysAsked.ShouldBeEmpty();
        (await Query(factory, db => db.ReportUsage.SumAsync(x => x.Views, Cancel))).ShouldBe(expected.Sum(x => x.Views));
    }

    [Fact]
    public async Task When_the_hourly_budget_runs_out_what_was_read_is_kept_and_the_next_import_goes_on()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var days = Readable();

        var run = await ImportAsync(factory, connection, new Flaky(usage: day => day == days[2]
            ? new PbiOps.PowerBi.Http.RateBudgetExceededException(PbiOps.PowerBi.Http.RouteAllowlist.ActivityEvents, Now, "Used up.")
            : null));

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Single(x => x.Name == SyncSteps.Usage).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Succeeded),
            x => x.Count.ShouldBe(2),
            x => x.Detail.ShouldBe($"2 days of the activity log were read. The hourly request budget ran out, so the next import reads the other {days.Count - 2} days."));
        (await Query(factory, db => db.UsageDays.CountAsync(Cancel))).ShouldBe(2);

        var next = new Flaky();
        (await ImportAsync(factory, connection, next)).Steps.Single(x => x.Name == SyncSteps.Usage).Count.ShouldBe(days.Count - 2);
        next.DaysAsked.ShouldBe(days.Skip(2));
    }

    [Fact]
    public async Task A_refused_activity_log_is_a_failed_part_of_the_import_and_nothing_else_is_lost()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var run = await ImportAsync(factory, connection, new Flaky(usage: _ => new HttpRequestException("activity log down")));

        run.Status.ShouldBe(SyncStatus.PartlySucceeded);
        run.Steps.Single(x => x.Name == SyncSteps.Usage).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Failed), x => x.Detail.ShouldBe("The source could not be reached."));
        run.Steps.Where(x => x.Name != SyncSteps.Usage).ShouldAllBe(x => x.Status == StepStatus.Succeeded);
        (await Query(factory, db => db.UsageDays.CountAsync(Cancel))).ShouldBe(0);
    }

    [Fact]
    public async Task An_owner_can_switch_the_activity_log_off_and_the_import_then_leaves_it_alone()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        await QueryServices(factory, async services =>
        {
            var db = services.GetRequiredService<FleetDbContext>();
            (await db.Connections.SingleAsync(Cancel)).ReadUsage(false);
            return await db.SaveChangesAsync(Cancel);
        });

        var reader = new Flaky();
        var run = await ImportAsync(factory, connection, reader);

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.ShouldNotContain(x => x.Name == SyncSteps.Usage);
        reader.DaysAsked.ShouldBeEmpty();
    }

    /* ------------------------------ Subscriptions ------------------------------ */

    /// <summary>Everyone listed by name with access to a workspace of the demo's UAT capacity, by their ID in Entra.</summary>
    private static List<Guid> UatPeople() =>
        [.. Uat.SelectMany(x => x.Access).Where(x => x.Kind == PrincipalKind.User && x.GraphId is not null).Select(x => x.GraphId!.Value).Distinct()];

    [Fact]
    public async Task The_subscriptions_of_everyone_with_access_are_read_and_those_on_imported_reports_are_kept()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var people = UatPeople();
        var expected = people.SelectMany(x => DemoFleet.Subscriptions(Uat, x)).ToList();
        expected.ShouldNotBeEmpty();

        var reader = new Flaky();
        var run = await ImportAsync(factory, connection, reader);

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Single(x => x.Name == SyncSteps.Subscriptions).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Succeeded), x => x.Count.ShouldBe(expected.Count), x => x.Detail.ShouldBeNull());
        reader.PeopleAsked.Order().ShouldBe(people.Order());

        var stored = await Query(factory, db => db.Subscriptions.AsNoTracking().ToListAsync(Cancel));
        stored.Select(x => (x.Id, x.OwnerId, x.ReportId)).Order().ShouldBe(expected.Select(x => (x.Id, x.OwnerId, x.ArtifactId)).Order());
        (await Query(factory, db => db.SubscriptionOwners.CountAsync(x => x.ReadAt != null, Cancel))).ShouldBe(people.Count);

        // Reading again finds the same and adds nothing.
        await ImportAsync(factory, connection, new Flaky());
        (await Query(factory, db => db.Subscriptions.CountAsync(Cancel))).ShouldBe(expected.Count);
    }

    [Fact]
    public async Task An_owner_who_loses_access_is_still_read_and_their_subscription_becomes_a_finding()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var workspace = Uat.First(x => x.Reports.Count > 0);
        var report = workspace.Reports[0];
        var pat = Guid.NewGuid();
        var granted = workspace with { Access = [.. workspace.Access, new WorkspaceAccessInfo("pat@example.test", "Pat Example", PrincipalKind.User, "Viewer", pat)] };
        var weekly = new SubscriptionInfo(Guid.NewGuid(), pat, report.Id, "Weekly numbers", true, "Weekly", "PDF", Now, DateTimeOffset.UtcNow.AddDays(200));
        var elsewhere = weekly with { Id = Guid.NewGuid(), ArtifactId = Guid.NewGuid(), Title = "Not in scope" };
        IReadOnlyList<SubscriptionInfo> Owned(Guid person) => person == pat ? [weekly, elsewhere] : [];

        await ImportAsync(factory, connection, new ScriptedReader([granted], subscriptions: Owned));
        (await Query(factory, db => db.Subscriptions.Select(x => x.Title).ToListAsync(Cancel))).ShouldBe(["Weekly numbers"]);
        (await QueryServices(factory, x => x.GetRequiredService<SubscriptionReader>().ReadAsync(Cancel))).ShouldHaveSingleItem()
            .ShouldSatisfyAllConditions(x => x.State.ShouldBe(SubscriptionState.Sending), x => x.Owner.ShouldBe("Pat Example"));

        // Pat is taken off the workspace. Their subscriptions are still read, and the one that sends from it is a finding.
        var reader = new ScriptedReader([workspace], subscriptions: Owned);
        await ImportAsync(factory, connection, reader);
        reader.PeopleAsked.ShouldContain(pat);
        var row = (await QueryServices(factory, x => x.GetRequiredService<SubscriptionReader>().ReadAsync(Cancel))).ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(x => x.State.ShouldBe(SubscriptionState.OwnerWithoutAccess), x => x.Owner.ShouldBe("Pat Example"), x => x.OwnerHasAccess.ShouldBeFalse());
        var finding = (await QueryServices(factory, x => x.GetRequiredService<FindingsReader>().ReadAsync(Cancel))).All
            .Single(x => x.Rule == FindingRules.SubscriptionOwnerWithoutAccess);
        finding.ShouldSatisfyAllConditions(
            x => x.SubjectType.ShouldBe("subscription"),
            x => x.SubjectName.ShouldBe("Weekly numbers"),
            x => x.Severity.ShouldBe(FindingSeverity.Warning),
            x => x.Text.ShouldStartWith($"It sends {report.Name} and was set up by Pat Example, who is no longer listed with access to {workspace.Name}."));

        // Once Pat has deleted it, it is gone; and with neither access nor a subscription, Pat is no longer asked.
        await ImportAsync(factory, connection, new ScriptedReader([workspace], subscriptions: _ => []));
        (await Query(factory, db => db.Subscriptions.CountAsync(Cancel))).ShouldBe(0);
        var last = new ScriptedReader([workspace], subscriptions: _ => []);
        await ImportAsync(factory, connection, last);
        last.PeopleAsked.ShouldNotContain(pat);
    }

    [Fact]
    public async Task When_the_hourly_budget_runs_out_the_people_not_reached_are_read_first_next_time()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);
        var workspace = Uat.First(x => x.Reports.Count > 0);
        var people = Enumerable.Range(1, 4).Select(i => (Id: Guid.NewGuid(), Name: $"Person {i}")).ToList();
        var listed = workspace with
        {
            Access = [.. workspace.Access, .. people.Select(x => new WorkspaceAccessInfo($"{x.Name}@example.test", x.Name, PrincipalKind.User, "Viewer", x.Id))],
        };
        var budget = 3;
        IReadOnlyList<SubscriptionInfo> Owned(Guid person) => budget-- > 0
            ? []
            : throw new PbiOps.PowerBi.Http.RateBudgetExceededException(PbiOps.PowerBi.Http.RouteAllowlist.UserSubscriptions, Now, "Used up.");

        var first = new ScriptedReader([listed], subscriptions: Owned);
        var run = await ImportAsync(factory, connection, first);
        var everyone = people.Count + 1;
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.Steps.Single(x => x.Name == SyncSteps.Subscriptions).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Succeeded),
            x => x.Detail.ShouldBe($"The subscriptions of 3 people of {everyone} were read. The hourly request budget ran out, so the next import reads the other {everyone - 3} people first."));

        // The next import starts with those it did not reach.
        var reached = first.PeopleAsked.Take(3).ToHashSet();
        var next = new ScriptedReader([listed], subscriptions: _ => []);
        await ImportAsync(factory, connection, next);
        next.PeopleAsked.Take(everyone - 3).ShouldAllBe(x => !reached.Contains(x));
        next.PeopleAsked.Count.ShouldBe(everyone);
    }

    [Fact]
    public async Task A_refused_subscription_read_is_a_failed_part_of_the_import_and_nothing_else_is_lost()
    {
        await using var factory = await FleetServerFactory.CreateAsync(postgres);
        var connection = await ConnectAsync(factory, DemoFleet.Uat);

        var run = await ImportAsync(factory, connection, new Flaky(subscriptions: _ => new HttpRequestException("admin API down")));

        run.Status.ShouldBe(SyncStatus.PartlySucceeded);
        run.Steps.Single(x => x.Name == SyncSteps.Subscriptions).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(StepStatus.Failed), x => x.Detail.ShouldBe("The source could not be reached. What was read before is kept."));
        run.Steps.Where(x => x.Name != SyncSteps.Subscriptions).ShouldAllBe(x => x.Status == StepStatus.Succeeded);
    }
}
