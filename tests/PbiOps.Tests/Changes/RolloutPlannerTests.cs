using System.Text;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;

namespace PbiOps.Tests.Changes;

public sealed class RolloutPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly string[] Twelve = [.. Enumerable.Range(1, 12).Select(i => $"Customer{i:00}")];

    private static Release ReleaseOf(CatalogKey key, string version = "2.0") =>
        Release.Create(Guid.NewGuid(), key, version, key.Name + ".rdl", 10, "00", "owner@example.com", Now);

    private static RolloutRequest Request(RolloutTarget? target = null, int? first = null, int? size = null) =>
        new(Guid.NewGuid(), target, first, size, null);

    /// <summary>Twelve customers, the last two of which lack the statement.</summary>
    private static PlanningFacts FleetWhereTwoLackTheStatement()
    {
        var facts = Facts.Build(Twelve);
        var lacking = facts.Workspaces.TakeLast(2).Select(x => x.Id).ToHashSet();
        return facts with { Items = [.. facts.Items.Where(x => !(x.Name == Facts.Statement.Name && lacking.Contains(x.WorkspaceId)))] };
    }

    [Fact]
    public void A_rollout_goes_to_a_few_customers_first_and_then_to_the_rest_in_groups()
    {
        var release = ReleaseOf(Facts.Statement);

        var draft = RolloutPlanner.Plan(Facts.Build(Twelve), release, Request(first: 2, size: 4)).Draft!;

        draft.Title.ShouldBe("Roll out Standard-Statement 2.0 to 12 customers");
        // Each customer: publish, then point it at the customer's own connection.
        draft.Steps.Count.ShouldBe(24);
        draft.Steps.Where((_, i) => i % 2 == 0).ShouldAllBe(x => x.Operation is PublishItem);
        draft.Steps.Where((_, i) => i % 2 == 1).ShouldAllBe(x => x.Operation is BindToConnection);

        var waves = draft.Steps.Where(x => x.Operation is PublishItem).GroupBy(x => x.Wave).Select(g => (Wave: g.Key, Customers: g.Count())).ToList();
        waves.ShouldBe([(1, 2), (2, 4), (3, 4), (4, 2)]);
        // In name order, and a customer's two steps are in the same wave.
        draft.Steps.Where(x => x.Operation is PublishItem).Select(x => x.CustomerName).ShouldBe(Twelve);
        draft.Steps.GroupBy(x => x.CustomerId).ShouldAllBe(g => g.Select(x => x.Wave).Distinct().Count() == 1);

        var first = (PublishItem)draft.Steps[0].Operation;
        (first.WorkspaceName, first.ItemName, first.Kind, first.ReleaseId, first.Version, first.Replaces)
            .ShouldBe(("ACME-PROD-Customer01", "Standard-Statement", CatalogKind.PaginatedReport, release.Id, "2.0", true));
        var bind = (BindToConnection)draft.Steps[1].Operation;
        (bind.ItemName, bind.Kind, bind.ConnectionName, bind.ItemId).ShouldBe(
            ("Standard-Statement", CatalogKind.PaginatedReport, "ACME-PROD-Customer01-Reports", Facts.Id("ACME-PROD-Customer01:statement")));
        draft.Notes.ShouldHaveSingleItem().ShouldStartWith("It goes out in 4 waves.");
    }

    [Fact]
    public void An_interactive_report_is_pointed_at_the_connection_its_model_already_reads_from()
    {
        var draft = RolloutPlanner.Plan(Facts.Build(Twelve), ReleaseOf(Facts.Dashboard), Request()).Draft!;

        var bind = draft.Steps.Select(x => x.Operation).OfType<BindToConnection>().First();
        (bind.Kind, bind.ItemName, bind.ItemId, bind.ConnectionName, bind.Connection.Id).ShouldBe(
            (CatalogKind.SemanticModel, "Sales-Analysis", Facts.Id("ACME-PROD-Customer01:model"), "ACME-PROD-Customer01-Warehouse", Facts.Id("ACME-PROD-Customer01:pg")));
        // By default one customer goes first and the rest follow twenty-five at a time.
        draft.Steps.Where(x => x.Operation is PublishItem).Select(x => x.Wave).ShouldBe([1, .. Enumerable.Repeat(2, 11)]);
    }

    [Fact]
    public void By_default_only_customers_that_have_the_item_get_the_new_release()
    {
        var facts = FleetWhereTwoLackTheStatement();

        var update = RolloutPlanner.Plan(facts, ReleaseOf(Facts.Statement), Request()).Draft!;
        var everyone = RolloutPlanner.Plan(facts, ReleaseOf(Facts.Statement), Request(RolloutTarget.EveryCustomer)).Draft!;

        update.Title.ShouldEndWith("to 10 customers");
        update.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldAllBe(x => x.Replaces);
        everyone.Title.ShouldEndWith("to 12 customers");
        everyone.Steps.Select(x => x.Operation).OfType<PublishItem>().Count(x => !x.Replaces).ShouldBe(2);
        everyone.Notes[0].ShouldBe("2 customers get this item for the first time. The others have it replaced.");
        // Where the item does not exist yet it is found by name once published.
        everyone.Steps.Select(x => x.Operation).OfType<BindToConnection>().Count(x => x.ItemId == null).ShouldBe(2);
    }

    [Fact]
    public void A_customer_without_a_connection_still_gets_the_release_and_the_plan_says_it_is_not_pointed_anywhere()
    {
        var facts = Facts.Build(Twelve);
        var orphan = facts.Customers[5];
        var without = facts with { Connections = [.. facts.Connections.Where(x => !x.CustomerIds.Contains(orphan.Id))] };

        var draft = RolloutPlanner.Plan(without, ReleaseOf(Facts.Statement), Request()).Draft!;

        draft.Steps.Count(x => x.CustomerId == orphan.Id).ShouldBe(1);
        draft.Notes.ShouldContain(x => x.StartsWith("For 1 customer it is published without being pointed at a connection") && x.EndsWith("Customer06."));
    }

    [Fact]
    public void A_rollout_that_would_reach_nobody_is_not_written()
    {
        var facts = Facts.Build(Twelve);
        var unknown = ReleaseOf(new CatalogKey("Nobody-Has-This", CatalogKind.PaginatedReport));

        RolloutPlanner.Plan(facts, unknown, Request()).Errors["target"].ShouldBe(
            ["No customer has this item, so there is nothing to update. Roll it out to one customer or to every customer instead."]);
        // A report nobody has yet goes to everyone, or to one customer, as something new: there are no others to replace it for.
        var everyone = RolloutPlanner.Plan(facts, unknown, Request(RolloutTarget.EveryCustomer)).Draft!;
        everyone.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldAllBe(x => !x.Replaces);
        everyone.Notes[0].ShouldBe("12 customers get this item for the first time.");
        var one = RolloutPlanner.Plan(facts, unknown, Request() with { CustomerId = facts.Customers[0].Id }).Draft!;
        (one.Title, one.Notes[0]).ShouldBe(("Roll out Nobody-Has-This 2.0 to 1 customer", "1 customer gets this item for the first time."));
        RolloutPlanner.Plan(facts, null, Request()).Errors["releaseId"].ShouldBe(["No such release."]);
        RolloutPlanner.Plan(facts, unknown, Request(first: 0)).Errors.Keys.ShouldBe(["firstWave"]);
        RolloutPlanner.Plan(facts, unknown, Request(size: 1001)).Errors.Keys.ShouldBe(["waveSize"]);
        RolloutPlanner.Plan(Facts.Build([]), unknown, Request(RolloutTarget.EveryCustomer)).Errors["target"].ShouldBe(["There are no customers with a workspace to publish to."]);
    }

    [Theory]
    [InlineData("Statement.rdl", "<?xml version=\"1.0\"?><Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\"><Body/></Report>", CatalogKind.PaginatedReport)]
    [InlineData("STATEMENT.RDL", "<Report/>", CatalogKind.PaginatedReport)]
    [InlineData("Sales.pbix", "PK\u0003\u0004rest-of-the-archive", CatalogKind.PowerBiReport)]
    public void A_report_file_is_recognised_by_what_is_in_it(string fileName, string content, CatalogKind kind)
    {
        ReleaseFile.Inspect(fileName, Encoding.UTF8.GetBytes(content)).ShouldBe(new ReleaseFile.Inspection(kind, null));
    }

    [Theory]
    [InlineData("Statement.rdl", "<Dataset/>", "This is not a paginated report definition")]
    [InlineData("Statement.rdl", "not xml at all", "This is not a paginated report definition")]
    // A document that declares a DTD could pull in files or addresses; it is refused, not parsed.
    [InlineData("Statement.rdl", "<!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><Report>&x;</Report>", "This is not a paginated report definition")]
    [InlineData("Sales.pbix", "<Report/>", "This is not a Power BI report file")]
    [InlineData("Sales.xlsx", "PK\u0003\u0004", "Upload a .rdl file for a paginated report or a .pbix file for a Power BI report.")]
    [InlineData("Statement.rdl", "", "The file is empty.")]
    public void A_file_that_is_not_a_report_is_refused_with_the_reason(string fileName, string content, string problem)
    {
        var inspection = ReleaseFile.Inspect(fileName, Encoding.UTF8.GetBytes(content));

        inspection.Kind.ShouldBeNull();
        inspection.Problem!.ShouldStartWith(problem);
    }

    [Fact]
    public void A_rollout_can_be_for_one_customer_alone_whether_or_not_it_has_the_item()
    {
        var facts = FleetWhereTwoLackTheStatement();
        var lacking = facts.Customers[^1];

        var draft = RolloutPlanner.Plan(facts, ReleaseOf(Facts.Statement), Request() with { CustomerId = lacking.Id }).Draft!;

        draft.Title.ShouldBe("Roll out Standard-Statement 2.0 to 1 customer");
        draft.Steps.ShouldAllBe(x => x.CustomerId == lacking.Id);
        // It lacks the item, and gets it: naming the customer is the choice.
        draft.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldHaveSingleItem().Replaces.ShouldBeFalse();
        draft.Steps.SelectMany(x => x.Operation.ExistingWorkspaces).Distinct().ShouldHaveSingleItem();

        RolloutPlanner.Plan(facts, ReleaseOf(Facts.Statement), Request() with { CustomerId = Guid.NewGuid() }).Errors["customerId"].ShouldBe(["No such customer."]);
    }
}
