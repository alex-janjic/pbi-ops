using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;

namespace PbiOps.Tests.Changes;

public sealed class ApprovalTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    private static ChangePlan Plan(params FleetOperation[] operations) => ChangePlan.Create(
        Guid.NewGuid(), PlanKind.Repair, new PlanDraft("A plan", [.. operations.Select(x => new StepDraft(x))], []), "writer@example.com", Now);

    private static readonly FleetOperation Refresh = new RefreshModel(Guid.NewGuid(), "UAT_Contoso", Guid.NewGuid(), "Sales");
    private static readonly FleetOperation Delete = new DeleteItem(Guid.NewGuid(), "UAT_Contoso", Guid.NewGuid(), "Invoice", CatalogKind.PaginatedReport);

    [Fact]
    public void A_plan_needs_a_second_person_only_when_the_rule_says_so()
    {
        var harmless = Plan(Refresh);
        var removing = Plan(Refresh, Delete);

        Approvals.Why(ApprovalRule.Off, removing).ShouldBeNull();
        Approvals.Why(ApprovalRule.RemovingPlans, harmless).ShouldBeNull();
        Approvals.Why(ApprovalRule.RemovingPlans, removing)
            .ShouldBe("It removes something (1 step), and plans that remove something need a second person before they are applied.");
        Approvals.Why(ApprovalRule.EveryPlan, harmless).ShouldBe("Every plan needs a second person before it is applied.");

        Approvals.Waiting(ApprovalRule.RemovingPlans, removing).ShouldBeTrue();
        Approvals.Waiting(ApprovalRule.RemovingPlans, harmless).ShouldBeFalse();
    }

    [Fact]
    public void The_writer_cannot_approve_their_own_plan_and_an_approval_is_given_once()
    {
        var plan = Plan(Delete);

        Approvals.WhyNot(ApprovalRule.RemovingPlans, plan, "WRITER@example.com").ShouldBe("You wrote this plan. Someone else on the team has to approve it.");
        Approvals.WhyNot(ApprovalRule.Off, plan, "second@example.com").ShouldBe("This plan needs no second person.");
        Approvals.WhyNot(ApprovalRule.RemovingPlans, plan, "second@example.com").ShouldBeNull();

        plan.Approve("second@example.com", Now);

        (plan.ApprovedBy, plan.ApprovedAt).ShouldBe(("second@example.com", Now));
        Approvals.Waiting(ApprovalRule.RemovingPlans, plan).ShouldBeFalse();
        Approvals.WhyNot(ApprovalRule.RemovingPlans, plan, "third@example.com").ShouldBe("second@example.com approved it already.");
    }

    [Fact]
    public void A_plan_that_has_started_is_no_longer_waiting_and_cannot_be_approved()
    {
        var plan = Plan(Delete);
        plan.Start(Now);

        Approvals.Waiting(ApprovalRule.EveryPlan, plan).ShouldBeFalse();
        Approvals.WhyNot(ApprovalRule.EveryPlan, plan, "second@example.com").ShouldBe("Only a plan that has not been started can be approved.");
        Should.Throw<InvalidOperationException>(() => plan.Approve("second@example.com", Now));
    }
}
