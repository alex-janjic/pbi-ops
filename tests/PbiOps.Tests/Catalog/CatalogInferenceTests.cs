using PbiOps.Core.Catalog;
using PbiOps.Core.Fleet;
using PbiOps.Simulator;

namespace PbiOps.Tests.Catalog;

public sealed class CatalogInferenceTests
{
    private static readonly Dictionary<CatalogKey, bool> NoDecisions = [];

    private static CustomerItem Item(Guid customer, string name, CatalogKind kind = CatalogKind.PaginatedReport, string? day = null) =>
        new(customer, new CatalogKey(name, kind), day is null ? null : DateOnly.Parse(day));

    /// <summary>The demo fleet's workspaces, one "customer" per workspace.</summary>
    private static List<CustomerItem> DemoItems()
    {
        var items = new List<CustomerItem>();
        foreach (var workspace in DemoFleet.Workspaces(DemoFleet.Uat.Id))
        {
            items.AddRange(workspace.Reports.Select(r => new CustomerItem(
                workspace.Id, new CatalogKey(r.Name, r.Kind == ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport),
                r.ModifiedAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null)));
            items.AddRange(workspace.SemanticModels.Select(m => new CustomerItem(workspace.Id, new CatalogKey(m.Name, CatalogKind.SemanticModel), null)));
        }

        return items;
    }

    [Fact]
    public void An_item_most_customers_have_is_standard_and_a_rare_one_is_not()
    {
        var customers = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToList();
        var items = customers.Select(c => Item(c, "Everywhere"))
            .Concat(customers.Take(9).Select(c => Item(c, "Almost")))
            .Concat(customers.Take(5).Select(c => Item(c, "Half")))
            .Concat(customers.Take(2).Select(c => Item(c, "Rare"))).ToList();

        var catalog = CatalogInference.Infer(items, NoDecisions);

        catalog.PopulatedCustomers.ShouldBe(10);
        catalog.Entries.Select(x => (x.Key.Name, x.Customers, x.IsStandard, x.Decided)).ShouldBe([
            ("Everywhere", 10, true, false), ("Almost", 9, true, false), ("Half", 5, true, false), ("Rare", 2, false, false)]);
        catalog.Entries[1].Coverage.ShouldBe(0.9);
    }

    [Fact]
    public void A_report_and_a_semantic_model_of_the_same_name_are_two_items()
    {
        var customer = Guid.NewGuid();

        var catalog = CatalogInference.Infer(
            [Item(customer, "Sales", CatalogKind.PowerBiReport), Item(customer, "Sales", CatalogKind.SemanticModel)], NoDecisions);

        catalog.Entries.Count.ShouldBe(2);
    }

    [Fact]
    public void An_operators_decision_wins_over_the_numbers_both_ways()
    {
        var customers = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToList();
        var items = customers.Select(c => Item(c, "Everywhere")).Concat(customers.Take(1).Select(c => Item(c, "Rare"))).ToList();
        var decisions = new Dictionary<CatalogKey, bool>
        {
            [new CatalogKey("Everywhere", CatalogKind.PaginatedReport)] = false,
            [new CatalogKey("Rare", CatalogKind.PaginatedReport)] = true,
        };

        var catalog = CatalogInference.Infer(items, decisions);

        catalog.Entries.Single(x => x.Key.Name == "Everywhere").IsStandard.ShouldBeFalse();
        catalog.Entries.Single(x => x.Key.Name == "Rare").IsStandard.ShouldBeTrue();
        catalog.Entries.ShouldAllBe(x => x.Decided);
    }

    [Fact]
    public void The_date_spread_says_how_many_days_and_which_day_most_copies_share()
    {
        var customers = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        var items = new List<CustomerItem>
        {
            Item(customers[0], "R", day: "2026-01-12"), Item(customers[1], "R", day: "2026-01-12"), Item(customers[2], "R", day: "2026-01-12"),
            Item(customers[3], "R", day: "2026-03-01"), Item(customers[4], "R", day: "2026-04-09"), Item(customers[5], "R"),
        };

        var entry = CatalogInference.Infer(items, NoDecisions).Entries.Single();

        (entry.DistinctDays, entry.CommonDay, entry.CommonDayCustomers).ShouldBe((3, new DateOnly(2026, 1, 12), 3));
    }

    [Fact]
    public void Missing_items_are_the_standard_ones_a_customer_lacks_and_an_empty_customer_lacks_all()
    {
        var customers = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToList();
        var empty = Guid.NewGuid();
        var items = customers.Select(c => Item(c, "A")).Concat(customers.Skip(1).Select(c => Item(c, "B")))
            .Concat(customers.Take(1).Select(c => Item(c, "Own"))).ToList();
        var catalog = CatalogInference.Infer(items, NoDecisions);

        var missing = new Expectations(catalog.Standard, []).Missing(items, [.. customers, empty]);

        missing[customers[0]].Select(x => x.Name).ShouldBe(["B"]);
        missing[customers[1]].ShouldBeEmpty();
        missing[empty].Select(x => x.Name).Order().ShouldBe(["A", "B"]);
        catalog.PopulatedCustomers.ShouldBe(10, "a customer with nothing does not make an item look optional");
    }

    [Fact]
    public void Nothing_imported_gives_an_empty_catalog()
    {
        var catalog = CatalogInference.Infer([], NoDecisions);

        (catalog.PopulatedCustomers, catalog.Entries.Count).ShouldBe((0, 0));
    }

    [Fact]
    public void A_report_nobody_has_is_listed_once_uploaded_and_is_standard_only_when_ruled_so()
    {
        var ruled = new CatalogKey("Ruled", CatalogKind.PaginatedReport);
        var waiting = new CatalogKey("Waiting", CatalogKind.PowerBiReport);
        var refused = new CatalogKey("Refused", CatalogKind.PaginatedReport);
        // A ruling on something that is neither held nor uploaded has no file behind it and is not an entry.
        var gone = new CatalogKey("Gone", CatalogKind.PaginatedReport);
        var decisions = new Dictionary<CatalogKey, bool> { [ruled] = true, [refused] = false, [gone] = true };

        var catalog = CatalogInference.Infer([], decisions, [ruled, waiting, refused, ruled]);

        catalog.PopulatedCustomers.ShouldBe(0);
        catalog.Entries.Select(x => (x.Key.Name, x.Customers, x.IsStandard, x.Decided)).ShouldBe([
            ("Refused", 0, false, true), ("Ruled", 0, true, true), ("Waiting", 0, false, false)]);
        catalog.Standard.ShouldBe([ruled]);

        // Every customer there is lacks it, which is exactly what ruling it standard asks to be shown.
        var customer = Guid.NewGuid();
        new Expectations(catalog.Standard, []).Missing([], [customer])[customer].ShouldBe([ruled]);
    }

    [Fact]
    public void An_uploaded_report_that_customers_have_is_counted_from_the_customers()
    {
        var key = new CatalogKey("Held", CatalogKind.PaginatedReport);
        var items = Enumerable.Range(0, 4).Select(_ => new CustomerItem(Guid.NewGuid(), key, null)).ToList();

        var entry = CatalogInference.Infer(items, NoDecisions, [key]).Entries.ShouldHaveSingleItem();

        (entry.Customers, entry.IsStandard, entry.Decided).ShouldBe((4, true, false));
    }

    [Fact]
    public void The_demo_fleet_yields_its_own_catalog_with_the_rare_items_left_out()
    {
        var items = DemoItems();

        var catalog = CatalogInference.Infer(items, NoDecisions);

        // Every catalog item shows up, plus nothing else in the workspaces.
        catalog.Entries.Count(x => x.Key.Kind == CatalogKind.SemanticModel).ShouldBe(DemoFleet.Catalog.Count(x => x.HasModel));
        // Rare by chance, or an add-on only some customers bought: neither is standard.
        var rare = DemoFleet.Catalog.Where(x => x.Coverage < CatalogInference.StandardShare).Select(x => x.Name).Concat(DemoFleet.AddOnReports).ToHashSet();
        // What a customer built for itself is in one workspace only, and never standard.
        catalog.Entries.Where(x => !x.IsStandard).Select(x => x.Key.Name).Where(x => !x.StartsWith(DemoFleet.OwnReportPrefix, StringComparison.Ordinal))
            .ToHashSet().IsSubsetOf(rare).ShouldBeTrue();
        catalog.Entries.Count(x => x.IsStandard && x.Coverage == 1.0).ShouldBeGreaterThan(catalog.Entries.Count / 2);
        catalog.Entries.Count(x => x.IsStandard && x.Coverage < 1.0).ShouldBeGreaterThan(5, "some standard items are missing here and there");

        var first = catalog.Entries.First(x => x.Key.Kind == CatalogKind.PaginatedReport);
        first.DistinctDays.ShouldBeGreaterThan(5);
        first.CommonDayCustomers.ShouldBeGreaterThan(10);
    }
}
