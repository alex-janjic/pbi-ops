using System.IO.Compression;
using System.Text;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;

namespace PbiOps.Tests.Changes;

/// <summary>
/// What a release's file says about itself, what changed between two of them, what is checked before one
/// goes out, and how a rollout is taken back. None of it asks Power BI anything.
/// </summary>
public sealed class ReleaseReviewTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    /* ------------------------------ Test files ------------------------------ */

    internal static string Parameter(string name, string type = "String", string? value = null, bool nullable = false, bool multi = false, bool fromQuery = false, params string[] choices) =>
        $"""<ReportParameter Name="{name}"><DataType>{type}</DataType>"""
        + (nullable ? "<Nullable>true</Nullable>" : "")
        + (multi ? "<MultiValue>true</MultiValue>" : "")
        + (value is not null ? $"<DefaultValue><Values><Value>{value}</Value></Values></DefaultValue>" : "")
        + (fromQuery ? "<DefaultValue><DataSetReference><DataSetName>Defaults</DataSetName><ValueField>Id</ValueField></DataSetReference></DefaultValue>" : "")
        + (choices.Length > 0 ? $"<ValidValues><ParameterValues>{string.Concat(choices.Select(x => $"<ParameterValue><Value>{x}</Value></ParameterValue>"))}</ParameterValues></ValidValues>" : "")
        + "</ReportParameter>";

    internal static string Source(string name, string provider = "ODBC", string connect = "Dsn=reports") =>
        $"""<DataSource Name="{name}"><ConnectionProperties><DataProvider>{provider}</DataProvider><ConnectString>{connect}</ConnectString></ConnectionProperties></DataSource>""";

    internal static string Dataset(string name, string source = "Main", string query = "select 1", params string[] fields) =>
        $"""<DataSet Name="{name}"><Query><DataSourceName>{source}</DataSourceName><CommandText>{query}</CommandText></Query><Fields>{string.Concat(fields.Select(x => $"""<Field Name="{x}" />"""))}</Fields></DataSet>""";

    internal static string Subreport(string report) => $"""<Tablix><Subreport Name="s"><ReportName>{report}</ReportName></Subreport></Tablix>""";

    internal static byte[] Rdl(string parameters = "", string sources = "", string datasets = "", string body = "") => Encoding.UTF8.GetBytes(
        $"""<?xml version="1.0"?><Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition"><DataSources>{sources}</DataSources><DataSets>{datasets}</DataSets><ReportParameters>{parameters}</ReportParameters><Body>{body}</Body></Report>""");

    internal static byte[] Pbix(bool model, params string[] pages)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var layout = "{\"sections\":[" + string.Join(",", pages.Select(x => $"{{\"displayName\":\"{x}\"}}")) + "]}";
            using (var stream = archive.CreateEntry("Report/Layout").Open()) stream.Write(Encoding.Unicode.GetBytes(layout));
            if (model)
            {
                using var stream = archive.CreateEntry("DataModel").Open();
                stream.Write([1, 2, 3]);
            }
        }

        return buffer.ToArray();
    }

    private static ReleaseFacts Read(byte[] rdl) => ReleaseInspector.Read(CatalogKind.PaginatedReport, rdl);

    /* ------------------------------- Reading ------------------------------- */

    [Fact]
    public void A_paginated_report_says_what_it_takes_what_it_reads_and_which_reports_it_needs_beside_it()
    {
        var facts = Read(Rdl(
            Parameter("Customer") + Parameter("Year", "Integer", "2026") + Parameter("Region", nullable: true) + Parameter("Ledger", fromQuery: true),
            Source("Main", "ODBC", "Dsn=reports;Pwd=secret") + """<DataSource Name="Shared"><DataSourceReference>/Shared/Finance</DataSourceReference></DataSource>""",
            Dataset("Lines", "Main", "select * from lines", "Id", "Amount"),
            Subreport("Invoice-SUB1") + Subreport("/Reports/Invoice-SUB1") + Subreport("Totals")));

        facts.Readable.ShouldBeTrue();
        // A value is needed only where there is no default of any kind and the parameter may not be left empty.
        facts.Parameters.Select(x => (x.Parameter.Name, x.NeedsValue)).ShouldBe([("Customer", true), ("Year", false), ("Region", false), ("Ledger", false)]);
        facts.DataSources.Select(x => (x.Name, x.Provider)).ShouldBe([("Main", "ODBC"), ("Shared", null)]);
        facts.DataSources.ShouldAllBe(x => !x.Fingerprint.Contains("secret") && x.Fingerprint.Length == 16);
        facts.Datasets.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Name.ShouldBe("Lines"), x => x.DataSource.ShouldBe("Main"), x => x.Fields.ShouldBe(["Id", "Amount"]));
        facts.Subreports.ShouldBe(["Invoice-SUB1", "Totals"]);

        Read("not xml at all"u8.ToArray()).ShouldSatisfyAllConditions(
            x => x.Readable.ShouldBeFalse(), x => x.Unreadable.ShouldBe("The file is not a report definition that can be read."));
    }

    [Fact]
    public void A_power_bi_report_says_its_pages_and_whether_it_brings_its_model()
    {
        var facts = ReleaseInspector.Read(CatalogKind.PowerBiReport, Pbix(model: true, "Overview", "Detail"));
        (facts.Readable, facts.CarriesModel).ShouldBe((true, true));
        facts.Pages.ShouldBe(["Overview", "Detail"]);

        ReleaseInspector.Read(CatalogKind.PowerBiReport, Pbix(model: false, "Overview")).CarriesModel.ShouldBe(false);

        // The newer layout keeps a small document per page.
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry("Report/definition/pages/a1/page.json").Open();
            stream.Write("""{"name":"a1","displayName":"Summary"}"""u8);
        }

        ReleaseInspector.Read(CatalogKind.PowerBiReport, buffer.ToArray()).Pages.ShouldBe(["Summary"]);

        ReleaseInspector.Read(CatalogKind.PowerBiReport, "PK not really"u8.ToArray()).ShouldSatisfyAllConditions(
            x => x.Readable.ShouldBeFalse(), x => x.Unreadable.ShouldBe("The file is not a Power BI report that can be read."));
    }

    /* ------------------------------ Comparing ------------------------------ */

    [Fact]
    public void Two_releases_that_declare_the_same_differ_in_nothing()
    {
        var one = Rdl(Parameter("Customer"), Source("Main"), Dataset("Lines", fields: ["Id"]), Subreport("Sub"));

        ReleaseDiff.Between(Read(one), Read(one)).ShouldBeEmpty();
        // What could not be read is not compared, and is not passed off as "no difference" by whoever shows it.
        ReleaseDiff.Between(ReleaseFacts.NotRead("x"), Read(one)).ShouldBeEmpty();
    }

    [Fact]
    public void Changes_to_parameters_say_whether_whoever_sends_them_has_to_follow()
    {
        var older = Read(Rdl(
            Parameter("Customer") + Parameter("Year", "String", "2026") + Parameter("Old") + Parameter("Status", multi: true, choices: ["Open", "Closed", "Void"])));
        var newer = Read(Rdl(
            Parameter("Customer") + Parameter("Year", "Integer") + Parameter("Region") + Parameter("Locale", value: "en") + Parameter("Status", choices: ["Open", "Closed"])));

        var changes = ReleaseDiff.Between(older, newer).ToDictionary(x => x.Name);

        changes.Keys.Order().ShouldBe(["Locale", "Old", "Region", "Status", "Year"]);
        changes["Region"].ShouldBe(new("parameter", ReleaseChangeKind.Added, "Region",
            "Parameter Region is new and needs a value: it has no default and may not be left empty. Whoever runs the report has to send it.", true));
        changes["Locale"].ShouldBe(new("parameter", ReleaseChangeKind.Added, "Locale",
            "Parameter Locale is new. It has a default or may be left empty, so nobody has to send it.", false));
        changes["Old"].ShouldSatisfyAllConditions(x => x.Kind.ShouldBe(ReleaseChangeKind.Removed), x => x.NeedsFollowing.ShouldBeTrue());
        changes["Year"].ShouldBe(new("parameter", ReleaseChangeKind.Changed, "Year",
            "Parameter Year: its type changed from String to Integer, it now needs a value.", true));
        changes["Status"].ShouldBe(new("parameter", ReleaseChangeKind.Changed, "Status",
            "Parameter Status: it now takes one value only, it no longer accepts Void.", true));
    }

    [Fact]
    public void Changes_to_what_a_report_reads_are_named_without_showing_where_it_points_or_what_it_asks()
    {
        var older = Read(Rdl(sources: Source("Main", "ODBC", "Dsn=a"), datasets: Dataset("Lines", "Main", "select a", "Id", "Amount") + Dataset("Gone")));
        var newer = Read(Rdl(
            sources: Source("Main", "ODBC", "Dsn=b") + Source("Archive", "SQL"),
            datasets: Dataset("Lines", "Main", "select a, b", "Id", "Total") + Dataset("New", "Archive"),
            body: Subreport("Totals")));

        var changes = ReleaseDiff.Between(older, newer);

        changes.Select(x => x.Text).ShouldBe(
        [
            "Data source Archive is new (SQL). It has to be pointed at a connection like the others.",
            "Data source Main points somewhere else in the file. A plan points it at the customer's connection either way.",
            "Dataset New is new.",
            "Dataset Gone is gone.",
            "Dataset Lines: its query changed, field added: Total, field removed: Amount.",
            "It now uses the subreport Totals, which has to be in the same workspace.",
        ]);
        changes.Where(x => x.NeedsFollowing).Select(x => x.Name).ShouldBe(["Archive", "Totals"]);
        changes.ShouldAllBe(x => !x.Text.Contains("Dsn=") && !x.Text.Contains("select"));
    }

    [Fact]
    public void A_power_bi_report_is_compared_by_its_pages_and_its_model()
    {
        var older = ReleaseInspector.Read(CatalogKind.PowerBiReport, Pbix(model: true, "Overview", "Detail"));
        var newer = ReleaseInspector.Read(CatalogKind.PowerBiReport, Pbix(model: false, "Overview", "Trends"));

        ReleaseDiff.Between(older, newer).Select(x => x.Text).ShouldBe(
        [
            "Page Trends is new.",
            "Page Detail is gone, or was renamed.",
            "The file no longer carries a semantic model. Publishing it does not bring one.",
        ]);
    }

    /* ------------------------------- Checking ------------------------------- */

    private static Release ReleaseOf(CatalogKey key, string version, byte[] content) => Release.Create(
        Guid.NewGuid(), key, version, key.Name + ".rdl", content.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)), "owner@example.com", Now);

    private static IReadOnlyList<ReleaseCheck> Check(
        PlanningFacts facts, byte[] content, byte[]? previous = null, IReadOnlyList<SiblingRelease>? siblings = null)
    {
        var release = ReleaseOf(Facts.Statement, "3", content);
        return ReleaseChecks.Run(facts, release, Read(content), previous is null ? null : Read(previous), previous is null ? null : "2", siblings ?? []);
    }

    [Fact]
    public void A_release_that_fits_everything_passes_each_check_and_says_what_was_looked_at()
    {
        var checks = Check(Facts.Build(["Alder", "Birch"]), Rdl(Parameter("Year", "Integer", "2026")));

        checks.ShouldAllBe(x => x.Status == CheckStatus.Ok);
        checks.Select(x => (x.Code, x.Text)).ShouldBe(
        [
            (ReleaseChecks.Connection, "For each of the 2 customers that would get it, the connection to point it at is known."),
        ]);
    }

    [Fact]
    public void A_subreport_some_customers_lack_is_a_problem_that_names_them()
    {
        var facts = Facts.Build(["Alder", "Birch", "Cedar"]);
        var alder = facts.Workspaces.First(x => x.Name.EndsWith("Alder", StringComparison.Ordinal));
        facts = facts with { Items = [.. facts.Items, new PlanItem(Guid.NewGuid(), alder.Id, "Statement-SUB1", CatalogKind.PaginatedReport)] };

        var check = Check(facts, Rdl(body: Subreport("Statement-SUB1"))).Single(x => x.Code == ReleaseChecks.Subreports);

        check.ShouldBe(new(ReleaseChecks.Subreports, CheckStatus.Problem, "Subreports",
            "It uses the subreport Statement-SUB1, which 2 customers that would get it do not have: Birch, Cedar. "
            + "A subreport has to be in the same workspace, so roll it out there first."));

        var everywhere = facts with { Items = [.. facts.Items, .. facts.Workspaces.Where(x => x.Id != alder.Id).Select(x => new PlanItem(Guid.NewGuid(), x.Id, "Statement-SUB1", CatalogKind.PaginatedReport))] };
        Check(everywhere, Rdl(body: Subreport("Statement-SUB1"))).Single(x => x.Code == ReleaseChecks.Subreports).Status.ShouldBe(CheckStatus.Ok);
    }

    [Fact]
    public void What_asks_more_of_a_caller_than_the_release_before_is_a_warning_and_the_same_file_twice_is_said()
    {
        var before = Rdl(Parameter("Customer") + Parameter("Old", value: "x"));
        var after = Rdl(Parameter("Customer") + Parameter("Region"));
        var release = ReleaseOf(Facts.Statement, "3", after);

        var checks = Check(Facts.Build(["Alder"]), after, before, siblings: [new(Guid.NewGuid(), "1", release.Sha256.ToUpperInvariant(), Now)]);

        checks.Single(x => x.Code == ReleaseChecks.SameFile).ShouldBe(new(ReleaseChecks.SameFile, CheckStatus.Warning, "The file",
            "This is the same file as release 1. Rolling it out replaces a report with an identical one."));
        checks.Single(x => x.Code == ReleaseChecks.Callers).ShouldSatisfyAllConditions(
            x => x.Status.ShouldBe(CheckStatus.Warning),
            x => x.Text.ShouldStartWith("A system that exports this report through the host API, sending what release 2 took, has to change with it. "),
            x => x.Text.ShouldContain("Parameter Region is new and needs a value"),
            x => x.Text.ShouldContain("Parameter Old is gone."));

        // Parameters that did not change raise no check at all; a change that asks nothing new passes.
        Check(Facts.Build(["Alder"]), before, before).ShouldNotContain(x => x.Code == ReleaseChecks.Callers);
        Check(Facts.Build(["Alder"]), Rdl(Parameter("Customer") + Parameter("Old", value: "y")), before)
            .Single(x => x.Code == ReleaseChecks.Callers).Status.ShouldBe(CheckStatus.Ok);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_said_once_and_a_customer_without_a_connection_is_named()
    {
        var unreadable = Check(Facts.Build(["Alder"]), "nonsense"u8.ToArray());
        unreadable.ShouldHaveSingleItem().ShouldBe(new(ReleaseChecks.Readable, CheckStatus.Warning, "Reading the file",
            "The file is not a report definition that can be read. Nothing in it could be checked. It can still be rolled out."));

        var facts = Facts.Build(["Alder", "Birch"]);
        var birch = facts.Customers.Single(x => x.Name == "Birch").Id;
        var without = facts with { Connections = [.. facts.Connections.Where(x => !x.CustomerIds.Contains(birch))] };
        Check(without, Rdl(sources: Source("Main") + Source("Other"))).ShouldSatisfyAllConditions(
            x => x.Single(c => c.Code == ReleaseChecks.Connection).ShouldBe(new(ReleaseChecks.Connection, CheckStatus.Warning, "Connections",
                "For 1 customer it cannot be told which connection it reads through, so it would be published without being pointed at one and show no data: Birch.")),
            x => x.Single(c => c.Code == ReleaseChecks.DataSources).Status.ShouldBe(CheckStatus.Warning));
    }

    /* ------------------------------ Rolling back ------------------------------ */

    private static readonly Release One = ReleaseOf(Facts.Statement, "1", Rdl());
    private static readonly Release Two = ReleaseOf(Facts.Statement, "2", Rdl(Parameter("A")));
    private static readonly Release Three = ReleaseOf(Facts.Statement, "3", Rdl(Parameter("B")));
    private static readonly IReadOnlyDictionary<Guid, Release> Releases = new[] { One, Two, Three }.ToDictionary(x => x.Id);

    /// <summary>A rollout of the release to every customer in the facts, carried out at the given moment.</summary>
    private static (ChangePlan Plan, List<Publication> Published) RolledOut(PlanningFacts facts, Release release, DateTimeOffset at, bool finish = true)
    {
        var draft = RolloutPlanner.Plan(facts, release, new RolloutRequest(release.Id, RolloutTarget.EveryCustomer, null, null, null)).Draft!;
        var plan = ChangePlan.Create(Guid.NewGuid(), PlanKind.Rollout, draft, "owner@example.com", at);
        plan.Start(at);
        foreach (var step in plan.Steps)
        {
            step.Begin(at);
            step.Complete(null, at);
        }

        if (finish) plan.Succeed(at);
        return (plan, [.. plan.Steps.Where(x => x.Operation is PublishItem).Select(x => (Step: x, Publish: (PublishItem)x.Operation)).Select(x => new Publication(
            plan.Id, PlanKind.Rollout, x.Step.Ordinal, x.Publish.Workspace.Value, Facts.Statement, x.Publish.ReleaseId, x.Publish.Version, x.Publish.Replaces, at))]);
    }

    [Fact]
    public void What_plans_published_is_the_record_of_which_release_is_where()
    {
        var facts = Facts.Build(["Alder", "Birch"]);
        var (_, first) = RolledOut(facts, Two, Now);
        var (_, second) = RolledOut(facts with { Customers = [facts.Customers[0]] }, Three, Now.AddHours(1));
        List<Publication> all = [.. first, .. second];
        var alder = first[0].WorkspaceId;

        Publications.Latest(all, alder, Facts.Statement)!.Version.ShouldBe("3");
        Publications.Before(all, second[0])!.Version.ShouldBe("2");
        Publications.Before(all, first[0]).ShouldBeNull();
        Publications.On(all, Two.Id).ShouldHaveSingleItem().WorkspaceId.ShouldBe(first[1].WorkspaceId);
        Publications.On(all, Three.Id).ShouldHaveSingleItem().WorkspaceId.ShouldBe(alder);
    }

    [Fact]
    public void A_rollback_publishes_again_what_each_customer_had_before_as_far_as_a_plan_put_it_there()
    {
        var facts = Facts.Build(["Alder", "Birch"]);
        var (_, earlier) = RolledOut(facts with { Customers = [facts.Customers[0]] }, Two, Now);
        var (rollout, published) = RolledOut(facts, Three, Now.AddHours(1));
        facts = facts with { Publications = [.. earlier, .. published] };

        var draft = RollbackPlanner.Plan(facts, rollout, Releases, new RollbackRequest(rollout.Id)).Draft!;

        // Alder had release 2 from an earlier plan and goes back to it. What Birch had came from somewhere else.
        draft.Title.ShouldBe("Roll back Standard-Statement 3 for 1 customer");
        var back = draft.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldHaveSingleItem();
        (back.Version, back.ReleaseId, back.Replaces, back.WorkspaceName).ShouldBe(("2", Two.Id, true, "ACME-PROD-Alder"));
        draft.Steps.Select(x => x.Operation.GetType()).ShouldBe([typeof(PublishItem), typeof(BindToConnection)]);
        draft.Steps.ShouldAllBe(x => x.CustomerName == "Alder" && !x.Operation.Destructive);
        draft.Notes.ShouldContain(
            "1 customer is left as it is: what it had before this rollout was not published by PBI-Ops, so there is no file to put back: Birch. "
            + "To publish a release there all the same, write this plan again and choose one.");
        draft.Notes[^1].ShouldStartWith("PBI-Ops keeps no copy of what a rollout replaces.");

        // Named a release for those, they get it, and the plan says it was a choice.
        var chosen = RollbackPlanner.Plan(facts, rollout, Releases, new RollbackRequest(rollout.Id, One.Id)).Draft!;
        chosen.Steps.Select(x => x.Operation).OfType<PublishItem>().Select(x => (x.WorkspaceName, x.Version)).ShouldBe([("ACME-PROD-Alder", "2"), ("ACME-PROD-Birch", "1")]);
        chosen.Notes.ShouldContain(
            "For 1 customer what was there before this rollout was not published by PBI-Ops, so it is not known. It gets release 1, as asked: Birch.");

        // A release that was deleted since cannot be published again: that customer is as unknown as the other.
        var deleted = RollbackPlanner.Plan(facts, rollout, new[] { One, Three }.ToDictionary(x => x.Id), new RollbackRequest(rollout.Id, One.Id)).Draft!;
        deleted.Steps.Select(x => x.Operation).OfType<PublishItem>().ShouldAllBe(x => x.Version == "1");
    }

    [Fact]
    public void A_report_the_rollout_gave_a_customer_for_the_first_time_stays_unless_removing_it_is_asked_for()
    {
        var all = Facts.Build(["Alder", "Birch"]);
        var birchMain = all.Workspaces.Single(x => x.Name == "ACME-PROD-Birch");
        var before = all with { Items = [.. all.Items.Where(x => !(x.WorkspaceId == birchMain.Id && x.Name == Facts.Statement.Name))] };
        var (earlier, first) = RolledOut(before with { Customers = [before.Customers[0]] }, Two, Now);
        var (rollout, published) = RolledOut(before, Three, Now.AddHours(1));
        // After the rollout Birch has the report, as the next import shows.
        var facts = all with { Publications = [.. first, .. published] };
        earlier.ShouldNotBeNull();

        var kept = RollbackPlanner.Plan(facts, rollout, Releases, new RollbackRequest(rollout.Id)).Draft!;
        kept.Steps.ShouldAllBe(x => x.CustomerName == "Alder");
        kept.Notes.ShouldContain(
            "1 customer got this report for the first time through the rollout. It is left in place: Birch. Write this plan again and ask for it to be removed, to take it away.");

        var removed = RollbackPlanner.Plan(facts, rollout, Releases, new RollbackRequest(rollout.Id, RemoveAdded: true)).Draft!;
        var delete = removed.Steps.Select(x => x.Operation).OfType<DeleteItem>().ShouldHaveSingleItem();
        (delete.WorkspaceName, delete.ItemName, delete.Kind, delete.Destructive).ShouldBe(("ACME-PROD-Birch", Facts.Statement.Name, CatalogKind.PaginatedReport, true));
        removed.Title.ShouldBe("Roll back Standard-Statement 3 for 2 customers");
        removed.Notes.ShouldContain("For 1 customer the report is removed, because the rollout was the first to give it to it: Birch.");

        // Not yet seen by an import, there is nothing to name for removal.
        var unseen = RollbackPlanner.Plan(before with { Publications = facts.Publications }, rollout, Releases, new RollbackRequest(rollout.Id, RemoveAdded: true)).Draft!;
        unseen.Steps.ShouldNotContain(x => x.Operation is DeleteItem);
        unseen.Notes.ShouldContain(x => x.StartsWith("For 1 customer the report the rollout added was not in the last import, so it cannot be removed yet: Birch."));
    }

    [Fact]
    public void A_rollback_leaves_alone_what_a_later_plan_published_and_is_refused_where_it_makes_no_sense()
    {
        var facts = Facts.Build(["Alder", "Birch"]);
        var (_, first) = RolledOut(facts, One, Now);
        var (rollout, published) = RolledOut(facts, Two, Now.AddHours(1));
        var (_, later) = RolledOut(facts with { Customers = [facts.Customers[0]] }, Three, Now.AddHours(2));
        facts = facts with { Publications = [.. first, .. published, .. later] };

        var draft = RollbackPlanner.Plan(facts, rollout, Releases, new RollbackRequest(rollout.Id)).Draft!;
        draft.Steps.Select(x => x.CustomerName).Distinct().ShouldBe(["Birch"]);
        draft.Notes.ShouldContain("1 customer has had another release published by a later plan and is left alone.");

        string Refused(ChangePlan? plan, RollbackRequest? request = null) =>
            RollbackPlanner.Plan(facts, plan, Releases, request ?? new RollbackRequest(plan?.Id)).Errors.Single().Value.Single();

        Refused(null).ShouldBe("No such plan.");
        var written = ChangePlan.Create(Guid.NewGuid(), PlanKind.Rollout, RolloutPlanner.Plan(facts, Three, new RolloutRequest(Three.Id, null, null, null, null)).Draft!, "o@example.com", Now);
        Refused(written).ShouldBe("This rollout has not been applied, so there is nothing to roll back.");
        var (running, _) = RolledOut(facts, Three, Now, finish: false);
        Refused(running).ShouldBe("This rollout is running. Stop it first.");
        running.Pause("Waiting after the first wave.");
        Refused(running).ShouldBe("This rollout could still go on. Cancel it first, so it does not carry on after it is rolled back.");
        running.Cancel(Now);
        RollbackPlanner.Refusal(running).ShouldBeNull("a cancelled rollout is over, and what it did can be taken back");

        var repair = ChangePlan.Create(Guid.NewGuid(), PlanKind.Repair, new PlanDraft("Repair", [], []), "o@example.com", Now);
        Refused(repair).ShouldBe("Only a rollout can be rolled back.");
        Refused(rollout, new RollbackRequest(rollout.Id, Guid.NewGuid())).ShouldBe("Choose a release of the same report.");
        Refused(rollout, new RollbackRequest(rollout.Id, Two.Id)).ShouldBe("That is the release being rolled back. Choose an earlier one.");

        // Everyone has moved on to a later release: there is nothing left of this rollout to take back.
        var (_, everyone) = RolledOut(facts, Three, Now.AddHours(3));
        RollbackPlanner.Plan(facts with { Publications = [.. facts.Publications!, .. everyone] }, rollout, Releases, new RollbackRequest(rollout.Id)).Errors["planId"]
            .ShouldBe(["There is nothing to roll back. 2 customers have had another release published by a later plan and are left alone."]);
    }
}
