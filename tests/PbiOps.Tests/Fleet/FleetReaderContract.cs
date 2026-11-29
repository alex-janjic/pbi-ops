using PbiOps.Core.Fleet;

namespace PbiOps.Tests.Fleet;

/// <summary>
/// What every fleet reader must do, whatever it reads from. A new reader gets
/// these tests by deriving from this class, so the simulator and the Power BI
/// reader are held to the same behaviour.
/// </summary>
public abstract class FleetReaderContract
{
    protected abstract IFleetReader CreateReader();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<List<WorkspaceInfo>> ReadWorkspaces(IFleetReader reader, params Guid[] capacityIds)
    {
        var workspaces = new List<WorkspaceInfo>();
        await foreach (var workspace in reader.GetWorkspacesAsync(capacityIds, Cancel)) workspaces.Add(workspace);
        return workspaces;
    }

    [Fact]
    public async Task The_check_reports_every_capability_exactly_once()
    {
        var results = await CreateReader().CheckAsync(Cancel);

        results.Select(x => x.Key).Order().ShouldBe(Capability.All.Order());
    }

    [Fact]
    public async Task Capacities_have_unique_ids_and_names()
    {
        var capacities = await CreateReader().GetCapacitiesAsync(Cancel);

        capacities.ShouldNotBeEmpty();
        capacities.Select(x => x.Id).ShouldBeUnique();
        capacities.ShouldAllBe(x => x.Id != Guid.Empty && !string.IsNullOrWhiteSpace(x.Name));
    }

    [Fact]
    public async Task Someone_who_owns_no_subscription_has_none()
    {
        (await CreateReader().GetSubscriptionsAsync(Guid.NewGuid(), Cancel)).ShouldBeEmpty();
    }

    [Fact]
    public async Task No_capacities_means_no_workspaces()
    {
        (await ReadWorkspaces(CreateReader())).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_capacity_yields_nothing()
    {
        (await ReadWorkspaces(CreateReader(), Guid.NewGuid())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Workspaces_come_only_from_the_capacities_asked_for()
    {
        var reader = CreateReader();
        var capacities = await reader.GetCapacitiesAsync(Cancel);
        var chosen = capacities[0].Id;

        var workspaces = await ReadWorkspaces(reader, chosen);

        workspaces.ShouldNotBeEmpty();
        workspaces.ShouldAllBe(x => x.CapacityId == chosen);
    }

    [Fact]
    public async Task Asking_for_a_capacity_twice_does_not_return_its_workspaces_twice()
    {
        var reader = CreateReader();
        var chosen = (await reader.GetCapacitiesAsync(Cancel))[0].Id;

        var workspaces = await ReadWorkspaces(reader, chosen, chosen);

        workspaces.Select(x => x.Id).ShouldBeUnique();
    }

    [Fact]
    public async Task Ids_are_unique_across_the_whole_estate()
    {
        var reader = CreateReader();
        var capacities = await reader.GetCapacitiesAsync(Cancel);

        var workspaces = await ReadWorkspaces(reader, [.. capacities.Select(x => x.Id)]);

        workspaces.Select(x => x.Id).ShouldBeUnique();
        workspaces.SelectMany(x => x.Reports).Select(x => x.Id).ShouldBeUnique();
        workspaces.SelectMany(x => x.SemanticModels).Select(x => x.Id).ShouldBeUnique();
    }

    [Fact]
    public async Task An_interactive_report_points_at_a_model_in_its_own_workspace()
    {
        var reader = CreateReader();
        var capacities = await reader.GetCapacitiesAsync(Cancel);

        foreach (var workspace in await ReadWorkspaces(reader, [.. capacities.Select(x => x.Id)]))
        {
            var models = workspace.SemanticModels.Select(x => x.Id).ToHashSet();
            foreach (var report in workspace.Reports.Where(x => x.SemanticModelId is not null))
            {
                models.ShouldContain(report.SemanticModelId!.Value, $"report {report.Name} in {workspace.Name}");
            }
        }
    }

    [Fact]
    public async Task The_capacity_workspace_count_matches_what_is_read()
    {
        var reader = CreateReader();

        foreach (var capacity in (await reader.GetCapacitiesAsync(Cancel)).Where(x => x.WorkspaceCount is not null))
        {
            (await ReadWorkspaces(reader, capacity.Id)).Count.ShouldBe(capacity.WorkspaceCount!.Value);
        }
    }

    /* ------------------------ Gateways, connections, lineage, refresh ------------------------ */

    [Fact]
    public async Task Gateways_and_connections_have_unique_ids_and_connections_name_known_gateways()
    {
        var reader = CreateReader();

        var gateways = await reader.GetGatewaysAsync(Cancel);
        var connections = await reader.GetConnectionsAsync(Cancel);

        gateways.ShouldNotBeEmpty();
        gateways.Select(x => x.Id).ShouldBeUnique();
        connections.ShouldNotBeEmpty();
        connections.Select(x => x.Id).ShouldBeUnique();
        var known = gateways.Select(x => x.Id).ToHashSet();
        connections.Where(x => x.GatewayId is not null).ShouldAllBe(x => known.Contains(x.GatewayId!.Value));
    }

    [Fact]
    public async Task Lineage_covers_only_models_in_the_workspaces_asked_for()
    {
        var reader = CreateReader();
        var capacity = (await reader.GetCapacitiesAsync(Cancel))[0].Id;
        var workspaces = (await ReadWorkspaces(reader, capacity)).Where(x => x.SemanticModels.Count > 0).ToList();
        var asked = workspaces.Take(3).ToList();
        var models = asked.SelectMany(x => x.SemanticModels).Select(x => x.Id).ToHashSet();

        var lineage = await reader.GetModelDatasourcesAsync([.. asked.Select(x => x.Id)], Cancel);

        lineage.ShouldNotBeEmpty();
        lineage.ShouldAllBe(x => models.Contains(x.SemanticModelId));
        lineage.Select(x => x.SemanticModelId).Distinct().Count().ShouldBe(models.Count, "every model in the demo estate has a data source");
        (await reader.GetModelDatasourcesAsync([], Cancel)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Lineage_for_more_than_a_hundred_workspaces_is_read_in_full()
    {
        var reader = CreateReader();
        var capacity = (await reader.GetCapacitiesAsync(Cancel))[0].Id;
        var workspaces = await ReadWorkspaces(reader, capacity);
        workspaces.Count.ShouldBeGreaterThan(100, "the first capacity must be big enough to need two scanner requests");

        var lineage = await reader.GetModelDatasourcesAsync([.. workspaces.Select(x => x.Id)], Cancel);

        lineage.Select(x => x.SemanticModelId).Distinct().Count().ShouldBe(workspaces.Sum(x => x.SemanticModels.Count));
    }

    [Fact]
    public async Task Lineage_points_at_connections_that_exist()
    {
        var reader = CreateReader();
        var capacity = (await reader.GetCapacitiesAsync(Cancel))[0].Id;
        var workspaces = (await ReadWorkspaces(reader, capacity)).Take(40).ToList();
        var connections = (await reader.GetConnectionsAsync(Cancel)).Select(x => x.Id).ToHashSet();

        var lineage = await reader.GetModelDatasourcesAsync([.. workspaces.Select(x => x.Id)], Cancel);

        // Most models find their connection; a few customers have none, which is exactly what a finding is for.
        ((double)lineage.Count(x => connections.Contains(x.DatasourceId)) / lineage.Count).ShouldBeGreaterThan(0.9);
    }

    [Fact]
    public async Task Refresh_states_cover_only_refreshable_models_on_the_capacities_asked_for()
    {
        var reader = CreateReader();
        var capacities = await reader.GetCapacitiesAsync(Cancel);
        // The last capacity that holds anything: an empty one has no refresh to report.
        var chosen = capacities.Last(x => x.WorkspaceCount is not 0).Id;
        var refreshable =(await ReadWorkspaces(reader, chosen)).SelectMany(x => x.SemanticModels).Where(x => x.IsRefreshable).Select(x => x.Id).ToHashSet();

        var states = await reader.GetRefreshStatesAsync([chosen], Cancel);

        states.Select(x => x.SemanticModelId).ShouldBeUnique();
        states.Select(x => x.SemanticModelId).ToHashSet().SetEquals(refreshable).ShouldBeTrue();
        states.ShouldContain(x => x.LastStatus == "Completed");
        (await reader.GetRefreshStatesAsync([], Cancel)).ShouldBeEmpty();
        (await reader.GetRefreshStatesAsync([Guid.NewGuid()], Cancel)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Views_are_counted_only_for_reports_in_the_workspaces_asked_for()
    {
        using var reader = CreateReader();
        var workspaces = (await ReadWorkspaces(reader, Simulator.DemoFleet.Uat.Id)).Take(20).ToList();
        var asked = workspaces.Select(x => x.Id).ToHashSet();
        var reports = workspaces.SelectMany(x => x.Reports).Select(x => x.Id).ToHashSet();

        // A week of weekdays, so something was opened.
        var views = new List<Core.Usage.ReportViews>();
        for (var day = new DateOnly(2026, 11, 16); day <= new DateOnly(2026, 11, 20); day = day.AddDays(1))
        {
            views.AddRange(await reader.GetReportViewsAsync(day, asked, Cancel));
        }

        views.ShouldNotBeEmpty();
        views.ShouldAllBe(x => asked.Contains(x.WorkspaceId) && reports.Contains(x.ReportId));
        views.ShouldAllBe(x => x.Views > 0 && x.Viewers >= 1 && x.Viewers <= x.Views);
        (await reader.GetReportViewsAsync(new DateOnly(2026, 11, 16), [], Cancel)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reading_stops_when_cancelled()
    {
        var reader = CreateReader();
        var chosen = (await reader.GetCapacitiesAsync(Cancel))[0].Id;
        using var cancellation = new CancellationTokenSource();

        var read = async () =>
        {
            await foreach (var _ in reader.GetWorkspacesAsync([chosen], cancellation.Token))
            {
                await cancellation.CancelAsync();
            }
        };

        await read.ShouldThrowAsync<OperationCanceledException>();
    }
}
