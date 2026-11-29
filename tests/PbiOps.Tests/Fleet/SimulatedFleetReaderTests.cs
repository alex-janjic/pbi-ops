using System.Text.RegularExpressions;
using PbiOps.Core.Fleet;
using PbiOps.Simulator;

namespace PbiOps.Tests.Fleet;

public sealed class SimulatedFleetReaderContractTests : FleetReaderContract
{
    protected override IFleetReader CreateReader() => new SimulatedFleetReader();
}

/// <summary>The demo fleet has to look like a real estate, or the screens built on it would mislead.</summary>
public sealed partial class DemoFleetTests
{
    private static readonly List<WorkspaceInfo> Production = [.. DemoFleet.Workspaces(DemoFleet.Production.Id)];

    private static List<WorkspaceInfo> Primary => Production;

    [GeneratedRegex(@"^(PROD|UAT)_[A-Za-z]+$")]
    private static partial Regex WorkspaceName();

    [Fact]
    public void It_is_the_same_fleet_every_time()
    {
        var again = DemoFleet.Workspaces(DemoFleet.Production.Id).ToList();

        again.Select(x => (x.Id, x.Name, x.Reports.Count, x.SemanticModels.Count))
            .ShouldBe(Production.Select(x => (x.Id, x.Name, x.Reports.Count, x.SemanticModels.Count)));
        again[7].Reports.ShouldBe(Production[7].Reports);
    }

    [Fact]
    public void There_is_one_workspace_per_customer()
    {
        DemoFleet.Customers.Count.ShouldBe(DemoFleet.CustomerCount);
        DemoFleet.Customers.ShouldBeUnique();
        Primary.Count.ShouldBe(DemoFleet.CustomerCount);
    }

    [Fact]
    public void Every_workspace_follows_the_naming_rule_and_names_are_unique()
    {
        var all = Production.Concat(DemoFleet.Workspaces(DemoFleet.Uat.Id)).ToList();

        all.ShouldAllBe(x => WorkspaceName().IsMatch(x.Name));
        all.Select(x => x.Name).ShouldBeUnique();
    }

    [Fact]
    public void A_few_customers_built_reports_of_their_own()
    {
        var own = Production.Where(x => x.Reports.Any(r => r.Name.StartsWith(DemoFleet.OwnReportPrefix, StringComparison.Ordinal))).ToList();

        ((double)own.Count / DemoFleet.CustomerCount).ShouldBeInRange(0.005, 0.06);
        var names = own.SelectMany(x => x.Reports).Where(r => r.Name.StartsWith(DemoFleet.OwnReportPrefix, StringComparison.Ordinal)).ToList();
        names.ShouldAllBe(r => r.Kind == ReportKind.Paginated && DemoFleet.Catalog.All(c => c.Name != r.Name));
    }

    [Fact]
    public void The_estate_is_mostly_paginated_reports()
    {
        var reports = Primary.SelectMany(x => x.Reports).ToList();

        ((double)reports.Count(x => x.Kind == ReportKind.Paginated) / reports.Count).ShouldBeInRange(0.65, 0.8);
        Primary.Where(x => x.Reports.Count > 0).Average(x => x.Reports.Count).ShouldBeInRange(80, 100);
        Primary.Where(x => x.Reports.Count > 0).Average(x => x.SemanticModels.Count).ShouldBeInRange(20, 26);
    }

    [Fact]
    public void A_core_of_standard_items_is_everywhere_and_the_rest_tails_off()
    {
        var populated = Primary.Where(x => x.Reports.Count > 0).ToList();
        var coverage = DemoFleet.Catalog.ToDictionary(
            item => item.Name,
            item => (double)populated.Count(w => w.Reports.Any(r => r.Name == item.Name)) / populated.Count);

        coverage.Count(x => x.Value == 1.0).ShouldBeGreaterThan(DemoFleet.Catalog.Count / 2);
        coverage.Count(x => x.Value is > 0.85 and < 1.0).ShouldBeGreaterThan(10, "some items are missing here and there");
        coverage.Count(x => x.Value < 0.4).ShouldBeInRange(1, 10, "a few items are rare");
    }

    [Fact]
    public void A_few_customers_were_never_fully_onboarded()
    {
        Primary.Count(x => x.Reports.Count == 0).ShouldBeInRange(1, 10);
    }

    [Fact]
    public void Every_workspace_has_the_three_standard_admins_and_a_few_have_an_extra_person()
    {
        Production.ShouldAllBe(x => x.Access.Count(a => a.Role == "Admin") == 3);
        Production.Count(x => x.Access.Count > 3).ShouldBeInRange(1, 30);
    }

    [Fact]
    public void Not_every_model_refreshes()
    {
        var models = Primary.SelectMany(x => x.SemanticModels).ToList();

        ((double)models.Count(x => x.IsRefreshable) / models.Count).ShouldBeInRange(0.85, 0.97);
    }

    [Fact]
    public void Releases_cluster_on_one_day_and_drift_afterwards()
    {
        var item = DemoFleet.Catalog[0].Name;
        var days = Primary.SelectMany(x => x.Reports).Where(x => x.Name == item)
            .GroupBy(x => x.ModifiedAt!.Value.Date).Select(x => x.Count()).OrderDescending().ToList();

        days[0].ShouldBeGreaterThan(100, "about a third of the fleet got the release on the same day");
        days.Count.ShouldBeGreaterThan(30, "the rest are spread over many days");
    }
}
