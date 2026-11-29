using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Findings;
using PbiOps.Simulator;
using PbiOps.Tests.Changes;

namespace PbiOps.Tests.Catalog;

/// <summary>
/// A pack is a set of reports only the customers given it should have. These tests hold what follows from
/// that everywhere it matters: what is standard, what is missing, what a plan publishes and to whom.
/// </summary>
public sealed class PackTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid Alder = Guid.NewGuid();
    private static readonly Guid Birch = Guid.NewGuid();
    private static readonly Guid Cedar = Guid.NewGuid();

    private static readonly CatalogKey Invoice = new("Invoice", CatalogKind.PaginatedReport);
    private static readonly CatalogKey Benchmark = new("Benchmark", CatalogKind.PaginatedReport);
    private static readonly CatalogKey Trends = new("Trends", CatalogKind.PaginatedReport);

    private static CustomerItem Has(Guid customer, CatalogKey key) => new(customer, key, null);

    private static PackFact Premium(params Guid[] customers) => new(Guid.NewGuid(), "Premium", [Benchmark, Trends], customers.ToHashSet());

    [Fact]
    public void A_customer_is_expected_to_have_the_standard_set_and_what_its_packs_add()
    {
        var expected = new Expectations([Invoice], [Premium(Alder)]);

        expected.Of(Alder).ShouldBe([Invoice, Benchmark, Trends]);
        expected.Of(Birch).ShouldBe([Invoice]);
        expected.PackOf(Alder, Benchmark).ShouldBe("Premium");
        expected.PackOf(Alder, Invoice).ShouldBeNull("a standard item is expected of everyone, not through a pack");
        expected.PackOf(Birch, Benchmark).ShouldBeNull();
        expected.OnlyFor(Benchmark)!.ShouldBe([Alder]);
        expected.OnlyFor(Invoice).ShouldBeNull();
    }

    [Fact]
    public void What_is_missing_follows_the_packs_a_customer_was_given()
    {
        var expected = new Expectations([Invoice], [Premium(Alder, Cedar)]);
        List<CustomerItem> items = [Has(Alder, Invoice), Has(Alder, Benchmark), Has(Birch, Invoice)];

        var missing = expected.Missing(items, [Alder, Birch, Cedar]);

        missing[Alder].ShouldBe([Trends]);
        missing[Birch].ShouldBeEmpty("it was not given the pack, so it lacks nothing");
        // A customer with nothing at all lacks everything it should have, its packs included.
        missing[Cedar].ShouldBe([Invoice, Benchmark, Trends]);
    }

    [Fact]
    public void An_item_from_a_pack_a_customer_was_not_given_is_named_and_everything_else_is_left_alone()
    {
        var own = new CatalogKey("Their own report", CatalogKind.PaginatedReport);
        var expected = new Expectations([Invoice], [Premium(Alder), new PackFact(Guid.NewGuid(), "Trial", [Trends], new HashSet<Guid>())]);
        List<CustomerItem> items = [Has(Alder, Benchmark), Has(Birch, Invoice), Has(Birch, Trends), Has(Birch, own)];

        var ungiven = expected.Ungiven(items);

        ungiven.Keys.ShouldBe([Birch]);
        ungiven[Birch].ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Key.ShouldBe(Trends), x => x.Packs.ShouldBe(["Premium", "Trial"]));

        // Without packs there is nothing a customer could have too much of.
        new Expectations([Invoice], []).Ungiven(items).ShouldBeEmpty();
    }

    [Fact]
    public void An_item_in_a_pack_is_not_taken_as_standard_however_many_have_it_unless_it_was_ruled_so()
    {
        List<CustomerItem> items = [Has(Alder, Benchmark), Has(Birch, Benchmark), Has(Alder, Trends), Has(Birch, Trends)];

        var plain = CatalogInference.Infer(items, new Dictionary<CatalogKey, bool>());
        plain.Entries.ShouldAllBe(x => x.IsStandard);

        var packed = CatalogInference.Infer(items, new Dictionary<CatalogKey, bool> { [Trends] = true }, packed: [Benchmark, Trends]);
        packed.Entries.Single(x => x.Key == Benchmark).IsStandard.ShouldBeFalse();
        packed.Entries.Single(x => x.Key == Trends).IsStandard.ShouldBeTrue("a ruling counts more than a pack");

        // A pack's item stays in the catalog when nobody has it any more.
        CatalogInference.Infer([], new Dictionary<CatalogKey, bool>(), packed: [Benchmark]).Entries.ShouldHaveSingleItem().Key.ShouldBe(Benchmark);
    }

    [Fact]
    public void Reports_the_same_customers_have_are_found_as_what_looks_like_a_pack()
    {
        var workspaces = DemoFleet.Workspaces(DemoFleet.Uat.Id).ToList();
        List<CustomerItem> items = [.. workspaces.SelectMany(w => w.Reports.Select(r =>
            new CustomerItem(w.Id, new CatalogKey(r.Name, r.Kind == Core.Fleet.ReportKind.Paginated ? CatalogKind.PaginatedReport : CatalogKind.PowerBiReport), null)))];
        var catalog = CatalogInference.Infer(items, new Dictionary<CatalogKey, bool>());
        var bought = workspaces.Where(w => w.Reports.Count(r => DemoFleet.AddOnReports.Contains(r.Name)) * 2 >= DemoFleet.AddOnReports.Count).Select(x => x.Id).ToList();
        bought.Count.ShouldBeGreaterThan(5);

        var suggestion = PackSuggestions.Find(catalog, items, []).First();

        suggestion.Items.Select(x => x.Name).Order().ShouldBe(DemoFleet.AddOnReports.Order());
        // Including the customer that lacks one of them: having most of a pack is having it.
        suggestion.CustomerIds.Order().ShouldBe(bought.Order());

        // Once it is a pack it is no longer suggested.
        var pack = new PackFact(Guid.NewGuid(), "Premium", [.. suggestion.Items], suggestion.CustomerIds.ToHashSet());
        PackSuggestions.Find(CatalogInference.Infer(items, new Dictionary<CatalogKey, bool>(), packed: pack.Items), items, [pack])
            .ShouldNotContain(x => x.Items.Any(i => DemoFleet.AddOnReports.Contains(i.Name)));
    }

    [Fact]
    public void A_single_report_or_one_only_one_customer_has_is_not_a_pack()
    {
        var own = new CatalogKey("Their own", CatalogKind.PaginatedReport);
        var also = new CatalogKey("Also their own", CatalogKind.PaginatedReport);
        // Three customers have the invoice; one has two reports nobody else has; one report is shared by two.
        List<CustomerItem> items =
        [
            Has(Alder, Invoice), Has(Birch, Invoice), Has(Cedar, Invoice), Has(Guid.NewGuid(), Invoice), Has(Guid.NewGuid(), Invoice),
            Has(Alder, own), Has(Alder, also), Has(Birch, Benchmark), Has(Cedar, Benchmark),
        ];

        PackSuggestions.Find(CatalogInference.Infer(items, new Dictionary<CatalogKey, bool>()), items, []).ShouldBeEmpty();

        // A report always has the customers its own model has. That is one thing, not two that go together.
        var sales = new CatalogKey("Sales", CatalogKind.PowerBiReport);
        var model = new CatalogKey("Sales", CatalogKind.SemanticModel);
        List<CustomerItem> pair = [.. items.Where(x => x.Key == Invoice), Has(Alder, sales), Has(Alder, model), Has(Birch, sales), Has(Birch, model)];
        PackSuggestions.Find(CatalogInference.Infer(pair, new Dictionary<CatalogKey, bool>()), pair, []).ShouldBeEmpty();
    }

    /* ------------------------------- Findings ------------------------------- */

    private static FleetFacts Fleet(Dictionary<Guid, List<CatalogKey>> missing) => new(
        new Dictionary<Guid, string> { [Alder] = "Alder", [Birch] = "Birch" },
        [new WorkspaceFact(Guid.NewGuid(), "UAT_Alder", Alder, 5), new WorkspaceFact(Guid.NewGuid(), "UAT_Birch", Birch, 5)],
        [], missing, [], [], [], new HashSet<Guid>(), RefreshWasRead: true, []);

    [Fact]
    public void A_missing_item_that_is_expected_through_a_pack_says_which_pack()
    {
        var facts = Fleet(new() { [Alder] = [Invoice, Benchmark], [Birch] = [Trends] }) with
        {
            MissingFromPack = new Dictionary<Guid, IReadOnlyDictionary<CatalogKey, string>>
            {
                [Alder] = new Dictionary<CatalogKey, string> { [Benchmark] = "Premium" },
                [Birch] = new Dictionary<CatalogKey, string> { [Trends] = "Premium" },
            },
        };

        var findings = FindingRules.Evaluate(facts);

        findings.Select(x => x.Rule).Distinct().ShouldBe([FindingRules.MissingStandard]);
        findings.Single(x => x.CustomerId == Alder).Text.ShouldBe("2 items it should have are missing: Invoice, Benchmark (Premium pack).");
        findings.Single(x => x.CustomerId == Birch).Text.ShouldBe("1 item it should have is missing: Trends (Premium pack).");
    }

    [Fact]
    public void Having_something_from_a_pack_that_was_not_given_is_a_finding_that_weighs_nothing_on_health()
    {
        var facts = Fleet(new()) with
        {
            Ungiven = new Dictionary<Guid, List<UngivenItem>>
            {
                [Alder] = [new(Benchmark, ["Premium"])],
                [Birch] = [new(Benchmark, ["Premium"]), new(Trends, ["Premium", "Trial"]), new(Invoice, ["Basics"]), new(new("Fourth", CatalogKind.PaginatedReport), ["Basics"])],
            },
        };

        var findings = FindingRules.Evaluate(facts);

        findings.ShouldAllBe(x => x.Rule == FindingRules.PackNotGiven && x.Severity == FindingSeverity.Info);
        findings.Single(x => x.CustomerId == Alder).Text.ShouldBe(
            "It has 1 item from a pack it was not given: Benchmark (Premium). Give it the pack, or dismiss this if the item is there on purpose.");
        findings.Single(x => x.CustomerId == Birch).Text.ShouldBe(
            "It has 4 items from packs it was not given: Benchmark (Premium), Trends (Premium, Trial), Invoice (Basics) and 1 more. "
            + "Give it the pack, or dismiss this if they are there on purpose.");
        RepairPlanner.Repairable.ShouldNotContain(FindingRules.PackNotGiven, "a repair never removes anything, and giving a pack is a person's call");
    }

    /* -------------------------------- Planners ------------------------------- */

    private static readonly CatalogKey AddOn = new("Premium-Benchmark", CatalogKind.PaginatedReport);

    /// <summary>Four customers; the first two were given a pack of one report, and only the first has it.</summary>
    private static PlanningFacts FleetWithAPack(out PackFact pack, IReadOnlyList<Finding>? findings = null)
    {
        var facts = Facts.Build(["Alder", "Birch", "Cedar", "Dune"], releases: Facts.Released(Facts.Statement, AddOn), findings: findings);
        var main = facts.Workspaces.First(x => x.CustomerId == facts.Customers[0].Id);
        pack = new PackFact(Guid.NewGuid(), "Premium", [AddOn], new HashSet<Guid> { facts.Customers[0].Id, facts.Customers[1].Id });
        return facts with { Items = [.. facts.Items, new PlanItem(Guid.NewGuid(), main.Id, AddOn.Name, AddOn.Kind)], Packs = [pack] };
    }

    private static Release ReleaseOf(CatalogKey key) => Release.Create(Guid.NewGuid(), key, "2.0", key.Name + ".rdl", 10, "00", "owner@example.com", Now);

    [Fact]
    public void A_rollout_to_the_customers_that_should_have_it_reaches_those_given_the_pack_and_nobody_else()
    {
        var facts = FleetWithAPack(out _);

        var draft = RolloutPlanner.Plan(facts, ReleaseOf(AddOn), new RolloutRequest(Guid.NewGuid(), RolloutTarget.CustomersThatShouldHaveIt, null, null, null)).Draft!;

        var published = draft.Steps.Select(x => x.Operation).OfType<PublishItem>().ToList();
        draft.Steps.Where(x => x.Operation is PublishItem).Select(x => x.CustomerName).ShouldBe(["Alder", "Birch"]);
        published.Select(x => x.Replaces).ShouldBe([true, false]);
        draft.Notes.ShouldNotContain(x => x.Contains("not given that pack"));

        // For a standard item the same target is every customer.
        var standard = RolloutPlanner.Plan(facts, ReleaseOf(Facts.Statement), new RolloutRequest(Guid.NewGuid(), RolloutTarget.CustomersThatShouldHaveIt, null, null, null)).Draft!;
        standard.Steps.Count(x => x.Operation is PublishItem).ShouldBe(4);
    }

    [Fact]
    public void Publishing_a_packs_report_to_everyone_says_who_gets_it_without_the_pack()
    {
        var facts = FleetWithAPack(out _);

        var draft = RolloutPlanner.Plan(facts, ReleaseOf(AddOn), new RolloutRequest(Guid.NewGuid(), RolloutTarget.EveryCustomer, null, null, null)).Draft!;

        draft.Steps.Count(x => x.Operation is PublishItem).ShouldBe(4);
        draft.Notes.ShouldContain(
            "This item is in a pack, and 2 customers that get it for the first time were not given that pack. "
            + "Give them the pack too, or it shows as an item from a pack they were not given.");
    }

    [Fact]
    public void A_rollout_to_those_that_should_have_it_is_not_written_when_nobody_should()
    {
        var facts = FleetWithAPack(out var pack);
        var nobody = facts with { Items = [.. facts.Items.Where(x => x.Name != AddOn.Name)], Packs = [pack with { CustomerIds = new HashSet<Guid>() }] };
        var request = new RolloutRequest(Guid.NewGuid(), RolloutTarget.CustomersThatShouldHaveIt, null, null, null);

        RolloutPlanner.Plan(nobody, ReleaseOf(AddOn), request).Errors["target"].ShouldBe(
            ["No customer has this item, and none was given a pack that holds it. Give the pack to a customer first, or roll it out to one customer."]);

        var loose = new CatalogKey("Loose", CatalogKind.PaginatedReport);
        RolloutPlanner.Plan(nobody, ReleaseOf(loose), request).Errors["target"].ShouldBe(
            ["No customer has this item, and it is neither standard nor in a pack, so nobody is expected to have it. Roll it out to one customer or to every customer instead."]);
    }

    [Fact]
    public void A_new_customer_given_a_pack_gets_its_reports_and_is_recorded_as_having_it_when_the_plan_is_applied()
    {
        var facts = FleetWithAPack(out var pack);

        var draft = OnboardingPlanner.Plan(facts, new OnboardRequest("Ember", null, null, null, Packs: [pack.Id])).Draft!;

        draft.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.ItemName).ShouldBe([Facts.Statement.Name, AddOn.Name], ignoreOrder: true);
        draft.Gives.ShouldNotBeNull().ShouldSatisfyAllConditions(x => x.CustomerKey.ShouldBe("ember"), x => x.PackIds.ShouldBe([pack.Id]));
        draft.Notes.ShouldContain("When this plan is applied, Ember is recorded as having the pack Premium.");

        var plan = ChangePlan.Create(Guid.NewGuid(), PlanKind.Onboard, draft, "owner@example.com", Now);
        plan.GivesTo.ShouldBe("ember");
        plan.GivesPacks.ShouldBe([pack.Id]);

        // Without a pack nothing of it is published and nothing is recorded.
        var plain = OnboardingPlanner.Plan(facts, new OnboardRequest("Ember", null, null, null)).Draft!;
        plain.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.ItemName).ShouldBe([Facts.Statement.Name]);
        plain.Gives.ShouldBeNull();

        OnboardingPlanner.Plan(facts, new OnboardRequest("Ember", null, null, null, Packs: [Guid.NewGuid()])).Errors["packs"]
            .ShouldBe(["Choose only from the packs that exist."]);
    }

    [Fact]
    public void A_new_customer_that_was_given_a_pack_ahead_of_time_gets_its_reports_without_the_plan_being_asked()
    {
        var facts = FleetWithAPack(out var pack);
        // Another system said what "Ember" bought before anyone set it up. A pack is given by the customer's key.
        var ahead = facts with { Packs = [pack with { CustomerKeys = new HashSet<string> { "ember" } }] };

        var draft = OnboardingPlanner.Plan(ahead, new OnboardRequest("Ember", null, null, null)).Draft!;

        draft.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.ItemName).ShouldBe([Facts.Statement.Name, AddOn.Name], ignoreOrder: true);
        draft.Notes.ShouldContain("Ember was already given the pack Premium, so its reports are part of this plan.");
        // It is on record already, so applying the plan has nothing to add, also when the pack is asked for again.
        draft.Gives.ShouldBeNull();
        var asked = OnboardingPlanner.Plan(ahead, new OnboardRequest("Ember", null, null, null, Packs: [pack.Id])).Draft!;
        asked.Gives.ShouldBeNull();
        asked.Steps.Count(x => x.Operation is PublishItem).ShouldBe(2);
        asked.Notes.ShouldNotContain(x => x.StartsWith("When this plan is applied"));

        // Someone else's name gets nothing from it.
        var other = OnboardingPlanner.Plan(ahead, new OnboardRequest("Fjord", null, null, null)).Draft!;
        other.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => x.ItemName).ShouldBe([Facts.Statement.Name]);
    }

    [Fact]
    public void A_repair_publishes_what_a_pack_expects_of_a_customer_and_only_of_that_customer()
    {
        var customers = Facts.Build(["Alder", "Birch", "Cedar", "Dune"]).Customers;
        List<Finding> findings = [.. customers.Select(x => new Finding(
            FindingRules.MissingStandard, FindingSeverity.Warning, "customer", x.Id.ToString(), x.Name, x.Id, "Something is missing."))];
        var facts = FleetWithAPack(out _, findings);

        var draft = RepairPlanner.Plan(facts, new RepairRequest([FindingRules.MissingStandard], null)).Draft!;

        // Birch was given the pack and lacks its report. Alder has it; Cedar and Dune were never given it.
        var published = draft.Steps.Where(x => x.Operation is PublishItem).ToList();
        published.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.CustomerName.ShouldBe("Birch"), x => ((PublishItem)x.Operation).ItemName.ShouldBe(AddOn.Name));
    }
}
