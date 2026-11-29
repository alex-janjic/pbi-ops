using PbiOps.Core.Customers;
using PbiOps.Simulator;

namespace PbiOps.Tests.Customers;

public sealed class NamingRuleTests
{
    private static List<string> Names(Guid capacityId) => [.. DemoFleet.Workspaces(capacityId).Select(x => x.Name)];

    private static (int Customers, int Unmatched) Count(NamingRule rule, IEnumerable<string> names)
    {
        var matches = names.Select(rule.Match).ToList();
        return (matches.Where(x => x is not null).GroupBy(x => x!.Key).Count(), matches.Count(x => x is null));
    }

    /* -------------------------------- Inference -------------------------------- */

    [Fact]
    public void One_environment_gives_one_start_and_one_customer_per_workspace()
    {
        var names = Names(DemoFleet.Production.Id);

        var rule = NamingRuleInference.Infer(names);

        rule.Prefixes.Select(x => (x.Text, x.Environment)).ShouldBe([("PROD_", "PROD")]);
        names.Count.ShouldBe(DemoFleet.CustomerCount);
        Count(rule, names).ShouldBe((DemoFleet.CustomerCount, 0));
    }

    [Fact]
    public void A_start_of_several_words_is_read_whole()
    {
        var names = DemoFleet.Customers.Take(76).Select(c => $"ACME-PROD-{c}").ToList();

        var rule = NamingRuleInference.Infer(names);

        rule.Prefixes.Select(x => (x.Text, x.Environment)).ShouldBe([("ACME-PROD-", "PROD")]);
        Count(rule, names).ShouldBe((76, 0));
    }

    [Fact]
    public void Two_environments_give_two_starts_and_the_same_customer_in_both_is_one_customer()
    {
        var names = Names(DemoFleet.Production.Id).Concat(Names(DemoFleet.Uat.Id)).ToList();

        var rule = NamingRuleInference.Infer(names);

        rule.Prefixes.Select(x => (x.Text, x.Environment)).OrderBy(x => x.Text).ShouldBe([("PROD_", "PROD"), ("UAT_", "UAT")]);
        Count(rule, names).Customers.ShouldBe(DemoFleet.CustomerCount, "the UAT customers are a subset of the production ones");
        rule.Match("UAT_" + DemoFleet.Customers[0])!.Environment.ShouldBe("UAT");
    }

    [Fact]
    public void A_customer_name_with_the_separator_in_it_stays_whole()
    {
        var names = Enumerable.Range(1, 30).Select(i => $"ACME-PROD-North-West-{i}").ToList();

        var rule = NamingRuleInference.Infer(names);

        rule.Match("ACME-PROD-North-West-7")!.DisplayName.ShouldBe("7", "North-West is shared by all, so it is read as part of the start");
        Count(rule, names).ShouldBe((30, 0));
    }

    [Fact]
    public void Names_with_nothing_in_common_give_an_empty_rule_and_every_workspace_is_its_own_customer()
    {
        string[] names = ["Finance reports", "Marketing", "Alder sandbox", "Q3 board pack", "Supply chain"];

        var rule = NamingRuleInference.Infer(names);

        rule.Prefixes.ShouldBeEmpty();
        Count(rule, names).ShouldBe((5, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Too_few_names_to_see_a_pattern_give_an_empty_rule(int count) =>
        NamingRuleInference.Infer([.. Enumerable.Range(0, count).Select(i => $"ACME-PROD-C{i}")]).Prefixes.ShouldBeEmpty();

    [Fact]
    public void A_few_odd_workspaces_do_not_spoil_the_rule_and_are_reported_as_not_matching()
    {
        var names = Names(DemoFleet.Uat.Id).Concat(["Sandbox", "Finance team", "DEMO-scratch"]).ToList();

        var rule = NamingRuleInference.Infer(names);

        rule.Prefixes.Select(x => x.Text).ShouldBe(["UAT_"]);
        Count(rule, names).Unmatched.ShouldBe(3);
    }

    [Fact]
    public void An_ending_is_part_of_the_customers_name()
    {
        var names = Enumerable.Range(1, 60).Select(i => $"ACME-PROD-C{i}").Append("ACME-PROD-C1-Old").ToList();

        var rule = NamingRuleInference.Infer(names);

        rule.Match("ACME-PROD-C1-Old")!.DisplayName.ShouldBe("C1-Old");
        Count(rule, names).ShouldBe((61, 0));
    }

    /* --------------------------------- Matching --------------------------------- */

    private static readonly NamingRule Rule = new(
        [new NamingPrefix("ACME-PROD-", "PROD"), new NamingPrefix("ACME-PROD-EU-", "PROD"), new NamingPrefix("ACME-UAT-", "UAT")]);

    [Theory]
    [InlineData("ACME-PROD-AlderLogistics", "alderlogistics", "AlderLogistics", "PROD")]
    [InlineData("acme-prod-alderlogistics", "alderlogistics", "alderlogistics", "PROD")]
    [InlineData("ACME-UAT-AlderLogistics-East", "alderlogistics-east", "AlderLogistics-East", "UAT")]
    [InlineData("ACME-PROD-EU-Birch", "birch", "Birch", "PROD")]
    [InlineData("  ACME-PROD-Birch  ", "birch", "Birch", "PROD")]
    public void A_name_is_read_as_start_and_customer(string name, string key, string display, string environment) =>
        Rule.Match(name).ShouldBe(new NameMatch(key, display, environment));

    [Theory]
    [InlineData("OTHER-PROD-Birch")]
    [InlineData("ACME-PROD-")]
    [InlineData("ACME-DEV-Birch")]
    [InlineData("")]
    public void A_name_that_does_not_follow_the_rule_is_not_matched(string name) => Rule.Match(name).ShouldBeNull();

    [Fact]
    public void An_empty_rule_takes_every_name_whole()
    {
        var rule = new NamingRule([]);

        rule.Match("Finance reports").ShouldBe(new NameMatch("finance reports", "Finance reports", null));
    }
}
