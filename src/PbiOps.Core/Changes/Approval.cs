namespace PbiOps.Core.Changes;

/// <summary>Which plans need a second person before they are applied. An owner chooses, for the whole installation.</summary>
public enum ApprovalRule
{
    /// <summary>Whoever may change things applies any plan alone.</summary>
    Off,

    /// <summary>A plan that removes something (a workspace, a report or model, a connection, someone's access) needs a second person.</summary>
    RemovingPlans,

    /// <summary>Every plan needs a second person.</summary>
    EveryPlan,
}

/// <summary>Whether a plan needs a second person, and whether a given person may be it.</summary>
public static class Approvals
{
    /// <summary>Why the plan needs a second person before it is applied. Null when it does not.</summary>
    public static string? Why(ApprovalRule rule, ChangePlan plan)
    {
        var removes = plan.Steps.Count(x => x.Operation.Destructive);
        return rule switch
        {
            ApprovalRule.EveryPlan => "Every plan needs a second person before it is applied.",
            ApprovalRule.RemovingPlans when removes > 0 =>
                $"It removes something ({(removes == 1 ? "1 step" : $"{removes:N0} steps")}), and plans that remove something need a second person before they are applied.",
            _ => null,
        };
    }

    /// <summary>True when the plan may not be started until someone other than its writer approves it.</summary>
    public static bool Waiting(ApprovalRule rule, ChangePlan plan) => plan.ApprovedAt is null && plan.Status == PlanStatus.Draft && Why(rule, plan) is not null;

    /// <summary>Why this person may not approve the plan, in a sentence. Null when they may.</summary>
    public static string? WhyNot(ApprovalRule rule, ChangePlan plan, string who)
    {
        if (plan.Status != PlanStatus.Draft) return "Only a plan that has not been started can be approved.";
        if (plan.ApprovedAt is not null) return $"{plan.ApprovedBy} approved it already.";
        if (Why(rule, plan) is null) return "This plan needs no second person.";
        return string.Equals(plan.CreatedBy, who, StringComparison.OrdinalIgnoreCase)
            ? "You wrote this plan. Someone else on the team has to approve it."
            : null;
    }
}
