using PbiOps.Core.Catalog;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;

namespace PbiOps.Tests.Findings;

public sealed class FindingRulesTests
{
    private static readonly Guid Alder = Guid.NewGuid();
    private static readonly Guid Birch = Guid.NewGuid();
    private static readonly WorkspaceFact AlderMain = new(Guid.NewGuid(), "UAT_Alder", Alder, 5);
    private static readonly WorkspaceFact BirchMain = new(Guid.NewGuid(), "UAT_Birch", Birch, 5);

    /// <summary>Two customers, each with a populated workspace, and nothing wrong.</summary>
    private static readonly FleetFacts Fine = new(
        new Dictionary<Guid, string> { [Alder] = "Alder", [Birch] = "Birch" },
        [AlderMain, BirchMain],
        [],
        new Dictionary<Guid, List<CatalogKey>>(),
        [],
        [],
        [],
        new HashSet<Guid>(),
        RefreshWasRead: true,
        []);

    private static ModelFact Model(WorkspaceFact workspace, string? status = "Completed", bool? schedule = true, string name = "Sales") =>
        new(Guid.NewGuid(), name, workspace.Id, status, schedule);

    private static ConnectionFact Connection(string name, string type, string? pattern, params Guid[] customers) =>
        new(Guid.NewGuid(), name, type, customers, pattern);

    [Fact]
    public void A_fleet_with_nothing_wrong_has_no_findings()
    {
        var facts = Fine with
        {
            Models = [Model(AlderMain), Model(BirchMain, status: null, schedule: null)],
            Connections = [Connection("UAT_Alder-pg", "PostgreSql", "-pg", Alder), Connection("UAT_Birch-pg", "PostgreSql", "-pg", Birch)],
            CustomersWithModelData = new HashSet<Guid> { Alder, Birch },
        };

        FindingRules.Evaluate(facts).ShouldBeEmpty();
    }

    [Fact]
    public void Every_rule_has_a_title_and_a_severity()
    {
        var rules = typeof(FindingRules).GetFields().Where(x => x.IsLiteral && x.FieldType == typeof(string)).Select(x => (string)x.GetRawConstantValue()!).ToList();

        rules.Count.ShouldBe(22);
        rules.ShouldBeUnique();
        FindingRules.Titles.Keys.Order().ShouldBe(rules.Order());
        FindingRules.Severities.Keys.Order().ShouldBe(rules.Order());
    }

    [Fact]
    public void A_failed_refresh_is_critical_and_names_the_model_and_its_customer()
    {
        var model = Model(AlderMain, status: "failed");

        var finding = FindingRules.Evaluate(Fine with { Models = [model, Model(BirchMain)] }).ShouldHaveSingleItem();

        finding.ShouldBe(new Finding(FindingRules.RefreshFailed, FindingSeverity.Critical, "model", model.Id.ToString(), "Sales", Alder, "The last refresh failed."));
        finding.Key.ShouldBe($"refresh-failed:{model.Id}");
    }

    [Fact]
    public void A_schedule_that_is_off_is_a_warning_and_stands_beside_a_failure()
    {
        var findings = FindingRules.Evaluate(Fine with { Models = [Model(AlderMain, status: "Failed", schedule: false)] });

        findings.Select(x => (x.Rule, x.Severity)).ShouldBe([
            (FindingRules.RefreshFailed, FindingSeverity.Critical), (FindingRules.ScheduleOff, FindingSeverity.Warning)]);
        findings.Select(x => x.Key).ShouldBeUnique();
    }

    [Fact]
    public void A_model_with_no_refresh_on_record_raises_nothing()
    {
        // Power BI keeps a record only for models that refreshed or have a schedule. A model without one reads live.
        FindingRules.Evaluate(Fine with { Models = [Model(AlderMain, status: null, schedule: null), Model(BirchMain, status: null, schedule: null)] })
            .ShouldBeEmpty();
    }

    [Fact]
    public void When_refresh_was_not_read_the_fleet_says_so_once_and_only_if_there_are_models()
    {
        var finding = FindingRules.Evaluate(Fine with { RefreshWasRead = false, Models = [Model(AlderMain, status: null), Model(BirchMain, status: null)] })
            .ShouldHaveSingleItem();
        (finding.Rule, finding.SubjectType, finding.CustomerId).ShouldBe((FindingRules.RefreshUnknown, "fleet", null));

        FindingRules.Evaluate(Fine with { RefreshWasRead = false }).ShouldBeEmpty();
    }

    [Fact]
    public void An_empty_workspace_is_said_once_not_as_every_standard_item_missing()
    {
        var facts = Fine with
        {
            Workspaces = [AlderMain with { Reports = 0 }, BirchMain],
            MissingStandard = new Dictionary<Guid, List<CatalogKey>> { [Alder] = [new("Invoice", CatalogKind.PaginatedReport)] },
        };

        var finding = FindingRules.Evaluate(facts).ShouldHaveSingleItem();

        (finding.Rule, finding.SubjectType, finding.SubjectId, finding.CustomerId).ShouldBe((FindingRules.NoReports, "customer", Alder.ToString(), Alder));
    }

    [Fact]
    public void Missing_standard_items_are_named_up_to_three()
    {
        static List<CatalogKey> Items(int count) => [.. Enumerable.Range(1, count).Select(x => new CatalogKey($"Report {x}", CatalogKind.PaginatedReport))];
        var facts = Fine with { MissingStandard = new Dictionary<Guid, List<CatalogKey>> { [Alder] = Items(1), [Birch] = Items(5) } };

        var findings = FindingRules.Evaluate(facts);

        findings.Select(x => x.Rule).Distinct().ShouldBe([FindingRules.MissingStandard]);
        findings.Single(x => x.CustomerId == Alder).Text.ShouldBe("1 standard item is missing: Report 1.");
        findings.Single(x => x.CustomerId == Birch).Text.ShouldBe("5 standard items are missing: Report 1, Report 2, Report 3 and 2 more.");
    }

    [Fact]
    public void A_missing_report_and_model_of_the_same_name_are_told_apart_by_kind()
    {
        var facts = Fine with
        {
            MissingStandard = new Dictionary<Guid, List<CatalogKey>>
            {
                [Alder] = [new("Sales", CatalogKind.PowerBiReport), new("Sales", CatalogKind.SemanticModel), new("Invoice", CatalogKind.PaginatedReport)],
            },
        };

        FindingRules.Evaluate(facts).ShouldHaveSingleItem().Text
            .ShouldBe("3 standard items are missing: Sales (report), Sales (semantic model), Invoice.");
    }

    [Fact]
    public void A_customer_whose_models_read_data_needs_a_connection_and_a_shared_one_counts_for_each()
    {
        var with = new HashSet<Guid> { Alder, Birch };

        FindingRules.Evaluate(Fine with { CustomersWithModelData = with }).Select(x => (x.Rule, x.CustomerId))
            .ShouldBe([(FindingRules.NoConnection, Alder), (FindingRules.NoConnection, Birch)], ignoreOrder: true);

        FindingRules.Evaluate(Fine with { CustomersWithModelData = with, Connections = [Connection("shared-warehouse", "Sql", null, Alder, Birch)] })
            .ShouldBeEmpty();

        // Without lineage nothing is known about what a customer's models read, so nothing is claimed.
        FindingRules.Evaluate(Fine).ShouldBeEmpty();
    }

    /// <summary>Thirty customers that each have the fleet's three usual connections of a kind.</summary>
    private static (FleetFacts Facts, List<Guid> Customers) UsualFleet()
    {
        var customers = Enumerable.Range(1, 30).Select(x => (Id: Guid.NewGuid(), Name: $"Customer{x:00}")).ToList();
        return (Fine with
        {
            Customers = customers.ToDictionary(x => x.Id, x => x.Name),
            Workspaces = [.. customers.Select(x => new WorkspaceFact(Guid.NewGuid(), $"UAT_{x.Name}", x.Id, 5))],
            Connections =
            [
                .. customers.SelectMany(x => new[] { "-Warehouse", "-PostgreSql", "-PostgreSql-Replica" }
                    .Select(pattern => Connection($"UAT_{x.Name}{pattern}", "PostgreSql", pattern, x.Id))),
            ],
        }, [.. customers.Select(x => x.Id)]);
    }

    [Fact]
    public void Several_connections_of_a_kind_are_fine_when_that_is_how_the_fleet_is_built()
    {
        FindingRules.Evaluate(UsualFleet().Facts).ShouldBeEmpty();
    }

    [Fact]
    public void A_connection_named_unlike_the_rest_of_the_fleet_is_worth_knowing()
    {
        var (fleet, customers) = UsualFleet();
        var facts = fleet with
        {
            Connections =
            [
                .. fleet.Connections,
                Connection("UAT_Customer01-PostgreSql-Backup", "PostgreSql", "-PostgreSql-Backup", customers[0]),
                Connection("UAT_Customer01-PostgreSql-Backup-2026-07-08", "PostgreSql", "-PostgreSql-Backup-2026-07-08", customers[0]),
                Connection("UAT_Customer02-PostgreSql-Backup", "PostgreSql", "-postgresql-backup", customers[1]),
                // The same ending on another kind of connection is a different pattern, and just as rare.
                Connection("UAT_Customer03-PostgreSql", "Odbc", "-PostgreSql", customers[2]),
            ],
        };

        var findings = FindingRules.Evaluate(facts);

        findings.Select(x => (x.Rule, x.Severity, x.SubjectType, x.CustomerId)).ShouldBe([
            (FindingRules.UnusualConnections, FindingSeverity.Info, "customer", customers[0]),
            (FindingRules.UnusualConnections, FindingSeverity.Info, "customer", customers[1]),
            (FindingRules.UnusualConnections, FindingSeverity.Info, "customer", customers[2])]);
        findings[0].Text.ShouldBe(
            "2 connections are named unlike the rest of the fleet: UAT_Customer01-PostgreSql-Backup, UAT_Customer01-PostgreSql-Backup-2026-07-08. They may be leftovers.");
        findings[1].Text.ShouldBe("1 connection is named unlike the rest of the fleet: UAT_Customer02-PostgreSql-Backup. It may be a leftover.");
        findings[0].Key.ShouldBe($"unusual-connections:{customers[0]}");
    }

    [Fact]
    public void A_small_fleet_has_too_little_to_learn_a_naming_pattern_from()
    {
        var facts = Fine with
        {
            Connections = [Connection("UAT_Alder-pg", "PostgreSql", "-pg", Alder), Connection("UAT_Birch-postgres-old", "PostgreSql", "-postgres-old", Birch)],
        };

        FindingRules.Evaluate(facts).ShouldBeEmpty();
    }

    [Fact]
    public void A_gateway_that_cannot_be_seen_is_one_finding_however_many_connections_sit_on_it()
    {
        var gateway = Guid.NewGuid();
        var facts = Fine with
        {
            UnseenDataSources = [new(Guid.NewGuid(), gateway, 3, [Alder]), new(Guid.NewGuid(), gateway, 2, [Birch]), new(Guid.NewGuid(), gateway, 1, [Alder])],
        };

        var finding = FindingRules.Evaluate(facts).ShouldHaveSingleItem();

        (finding.Rule, finding.Severity, finding.SubjectType, finding.SubjectId, finding.CustomerId)
            .ShouldBe((FindingRules.UnseenGateway, FindingSeverity.Warning, "gateway", gateway.ToString(), null));
        finding.Text.ShouldBe(
            "6 semantic models of 2 customers read through a gateway this sign-in cannot see, so the 3 connections they use on it are not listed. Ask for access to that gateway to see them.");
    }

    [Fact]
    public void A_data_source_missing_from_a_gateway_that_can_be_seen_is_put_to_its_customer_when_there_is_one()
    {
        var facts = Fine with
        {
            UnseenDataSources = [new(Guid.NewGuid(), null, 1, [Alder]), new(Guid.NewGuid(), null, 4, [Alder, Birch]), new(Guid.NewGuid(), null, 2, [])],
        };

        var findings = FindingRules.Evaluate(facts);

        findings.ShouldAllBe(x => x.Rule == FindingRules.UnseenDataSource && x.Severity == FindingSeverity.Info && x.SubjectType == "data-source");
        findings.Select(x => x.CustomerId).ShouldBe([Alder, null, null]);
        findings[0].Text.ShouldBe("1 semantic model of Alder reads from a data source that is not among the connections on its gateway. It may have been deleted.");
        findings[1].Text.ShouldStartWith("4 semantic models of 2 customers read from");
        findings[2].Text.ShouldStartWith("2 semantic models read from");
    }

    [Fact]
    public void What_matches_no_customer_is_listed_once_customers_exist_and_not_before()
    {
        var facts = Fine with
        {
            Workspaces = [AlderMain, BirchMain, new WorkspaceFact(Guid.NewGuid(), "Finance sandbox", null, 3)],
            Connections = [Connection("someone-elses", "Sql", null)],
        };

        FindingRules.Evaluate(facts).Select(x => (x.Rule, x.Severity, x.SubjectName)).ShouldBe([
            (FindingRules.ConnectionWithoutCustomer, FindingSeverity.Info, "someone-elses"),
            (FindingRules.WorkspaceUnmatched, FindingSeverity.Info, "Finance sandbox")]);

        FindingRules.Evaluate(facts with { Customers = new Dictionary<Guid, string>() }).ShouldBeEmpty();
    }

    [Fact]
    public void Access_that_differs_says_what_is_extra_and_what_is_lacking()
    {
        var facts = Fine with
        {
            AccessExceptions =
            [
                new(AlderMain.Id, ["Pat Example (Member)"], ["Fleet Admins (Admin)"]),
                new(BirchMain.Id, [], ["Fleet Admins (Admin)", "Support (Viewer)"]),
                new(Guid.NewGuid(), ["Nobody (Admin)"], []),
            ],
        };

        var findings = FindingRules.Evaluate(facts);

        findings.Select(x => (x.Rule, x.SubjectType, x.SubjectName, x.CustomerId)).ShouldBe([
            (FindingRules.AccessDiffers, "workspace", "UAT_Alder", Alder), (FindingRules.AccessDiffers, "workspace", "UAT_Birch", Birch)]);
        findings[0].Text.ShouldBe("Has in addition: Pat Example (Member). Lacks: Fleet Admins (Admin).");
        findings[1].Text.ShouldBe("Lacks: Fleet Admins (Admin), Support (Viewer).");
    }

    [Fact]
    public void Each_part_of_the_import_that_failed_is_a_finding_about_the_fleet()
    {
        var findings = FindingRules.Evaluate(Fine with { FailedImportSteps = [("lineage", "Scanner down."), ("connections", "Skipped.")] });

        findings.Select(x => (x.Rule, x.Severity, x.SubjectType, x.Key, x.Text)).ShouldBe([
            (FindingRules.ImportStepFailed, FindingSeverity.Warning, "fleet", "import-step-failed:lineage", "Scanner down."),
            (FindingRules.ImportStepFailed, FindingSeverity.Warning, "fleet", "import-step-failed:connections", "Skipped.")]);
    }

    [Fact]
    public void A_subscription_that_sends_nothing_or_whose_owner_lost_access_is_a_finding_and_one_that_sends_is_not()
    {
        SubscriptionFact Subscription(string title, SubscriptionState state, DateTimeOffset? endsAt = null) =>
            new(Guid.NewGuid(), title, Guid.NewGuid(), "Standard-Sales-Statement", true, AlderMain.Id, "Pat Example", state, endsAt);

        var facts = Fine with
        {
            Subscriptions =
            [
                Subscription("Monthly statement", SubscriptionState.OwnerWithoutAccess),
                Subscription("Weekly statement", SubscriptionState.Ended, new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero)),
                Subscription("Daily statement", SubscriptionState.Ending, new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero)),
                Subscription("Old statement", SubscriptionState.Off),
                Subscription("Fine statement", SubscriptionState.Sending),
            ],
        };

        var findings = FindingRules.Evaluate(facts);

        findings.Select(x => (x.Rule, x.Severity, x.SubjectType, x.SubjectName, x.CustomerId)).ShouldBe(
        [
            (FindingRules.SubscriptionOwnerWithoutAccess, FindingSeverity.Warning, "subscription", "Monthly statement", Alder),
            (FindingRules.SubscriptionEnds, FindingSeverity.Info, "subscription", "Weekly statement", Alder),
            (FindingRules.SubscriptionEnds, FindingSeverity.Info, "subscription", "Daily statement", Alder),
            (FindingRules.SubscriptionOff, FindingSeverity.Info, "subscription", "Old statement", Alder),
        ]);
        findings.Select(x => x.Text).ShouldBe(
        [
            "It sends Standard-Sales-Statement and was set up by Pat Example, who is no longer listed with access to UAT_Alder. "
            + "Power BI sends a subscription as the person who owns it, so it fails once they cannot open the report. If they have access through a group, dismiss this.",
            "It sent Standard-Sales-Statement until 2 Nov 2026, its end date in Power BI, and sends nothing now. Its owner, Pat Example, can give it a later end date.",
            "It sends Standard-Sales-Statement and stops on 3 Dec 2026, its end date in Power BI. Its owner, Pat Example, can give it a later one.",
            "It is switched off in Power BI, so Standard-Sales-Statement is not sent. Pat Example set it up. Dismiss this if it is off on purpose.",
        ]);
    }

    [Theory]
    [InlineData(false, -5, true, SubscriptionState.Off)]
    [InlineData(true, -5, false, SubscriptionState.Ended)]
    [InlineData(true, 3, false, SubscriptionState.OwnerWithoutAccess)]
    [InlineData(true, 3, true, SubscriptionState.Ending)]
    [InlineData(true, 14, true, SubscriptionState.Ending)]
    [InlineData(true, 15, true, SubscriptionState.Sending)]
    [InlineData(true, null, true, SubscriptionState.Sending)]
    public void A_subscriptions_state_puts_what_stops_it_sending_first(bool enabled, int? endsInDays, bool ownerHasAccess, SubscriptionState expected)
    {
        var now = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        SubscriptionRules.StateOf(enabled, endsInDays is { } days ? now.AddDays(days) : null, ownerHasAccess, now).ShouldBe(expected);
    }
}
