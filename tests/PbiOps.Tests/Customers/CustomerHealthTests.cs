using PbiOps.Core.Customers;
using PbiOps.Core.Findings;

namespace PbiOps.Tests.Customers;

public sealed class CustomerHealthTests
{
    private static readonly Guid Customer = Guid.NewGuid();

    private static Finding Of(string rule, FindingSeverity severity, string type = "customer", string name = "Alder", string text = "Something.") =>
        new(rule, severity, type, Guid.NewGuid().ToString(), name, Customer, text);

    [Fact]
    public void No_findings_is_healthy_with_no_reasons()
    {
        var health = CustomerHealthRules.FromFindings([], refreshIsUnknown: false);

        (health.Status, health.Reasons.Count).ShouldBe((HealthStatus.Healthy, 0));
    }

    [Fact]
    public void Findings_that_are_only_worth_knowing_do_not_change_health()
    {
        var health = CustomerHealthRules.FromFindings([Of(FindingRules.WorkspaceUnmatched, FindingSeverity.Info)], false);

        (health.Status, health.Reasons.Count).ShouldBe((HealthStatus.Healthy, 0));
    }

    [Fact]
    public void A_critical_finding_is_unhealthy_and_a_warning_is_a_warning()
    {
        CustomerHealthRules.FromFindings([Of(FindingRules.RefreshFailed, FindingSeverity.Critical)], false).Status.ShouldBe(HealthStatus.Unhealthy);
        CustomerHealthRules.FromFindings([Of(FindingRules.ScheduleOff, FindingSeverity.Warning)], false).Status.ShouldBe(HealthStatus.Warning);
    }

    [Fact]
    public void One_finding_names_its_model_and_several_of_a_rule_become_one_sentence()
    {
        var one = CustomerHealthRules.FromFindings(
            [Of(FindingRules.RefreshFailed, FindingSeverity.Critical, "model", "Sales-Analysis", "The last refresh failed.")], false);
        one.Reasons.ShouldHaveSingleItem().ShouldBe(new HealthReason(FindingRules.RefreshFailed, "Sales-Analysis: the last refresh failed."));

        var several = CustomerHealthRules.FromFindings(
            [.. Enumerable.Range(0, 3).Select(_ => Of(FindingRules.ScheduleOff, FindingSeverity.Warning, "model"))], false);
        several.Reasons.ShouldHaveSingleItem().Text.ShouldBe("The refresh schedules of 3 semantic models are switched off.");
    }

    [Fact]
    public void The_worst_finding_decides_and_every_rule_is_listed_worst_first()
    {
        var health = CustomerHealthRules.FromFindings(
            [Of(FindingRules.MissingStandard, FindingSeverity.Warning), Of(FindingRules.RefreshFailed, FindingSeverity.Critical), Of(FindingRules.AccessDiffers, FindingSeverity.Warning)], false);

        health.Status.ShouldBe(HealthStatus.Unhealthy);
        health.Reasons.Select(x => x.Code).ShouldBe([FindingRules.RefreshFailed, FindingRules.MissingStandard, FindingRules.AccessDiffers]);
    }

    [Fact]
    public void When_refresh_state_was_not_read_the_answer_is_unknown_never_healthy()
    {
        var health = CustomerHealthRules.FromFindings([], refreshIsUnknown: true);

        health.Status.ShouldBe(HealthStatus.Unknown);
        health.Reasons.Select(x => x.Code).ShouldBe([FindingRules.RefreshUnknown]);
    }

    [Fact]
    public void A_known_failure_outranks_missing_information_which_outranks_a_warning()
    {
        CustomerHealthRules.FromFindings([Of(FindingRules.RefreshFailed, FindingSeverity.Critical)], refreshIsUnknown: true).Status.ShouldBe(HealthStatus.Unhealthy);
        CustomerHealthRules.FromFindings([Of(FindingRules.ScheduleOff, FindingSeverity.Warning)], refreshIsUnknown: true).Status.ShouldBe(HealthStatus.Unknown);
    }
}
