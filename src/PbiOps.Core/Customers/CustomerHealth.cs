using PbiOps.Core.Findings;

namespace PbiOps.Core.Customers;

public enum HealthStatus
{
    Healthy,

    /// <summary>Something is off but reports still work. Look when you can.</summary>
    Warning,

    /// <summary>Something is broken for this customer.</summary>
    Unhealthy,

    /// <summary>There is not enough fresh information to say. Never shown as healthy.</summary>
    Unknown,
}

/// <param name="Code">The rule behind the reason.</param>
/// <param name="Text">The reason in a sentence.</param>
public sealed record HealthReason(string Code, string Text);

public sealed record CustomerHealth(HealthStatus Status, IReadOnlyList<HealthReason> Reasons);

/// <summary>
/// A customer's health is the roll-up of its findings: nothing else decides it.
/// So what the Fleet screen shows and what the Findings list shows can never
/// disagree, and dismissing a finding is what makes a customer healthy again.
/// </summary>
public static class CustomerHealthRules
{
    /// <param name="findings">The customer's findings that have not been dismissed.</param>
    /// <param name="refreshIsUnknown">True when refresh state was not read and this customer has semantic models.</param>
    public static CustomerHealth FromFindings(IReadOnlyCollection<Finding> findings, bool refreshIsUnknown)
    {
        var counted = findings.Where(x => x.Severity != FindingSeverity.Info).ToList();

        // One reason per rule, so twenty models with a schedule off read as one sentence, not twenty.
        var reasons = counted.GroupBy(x => x.Rule)
            .OrderBy(g => g.Min(x => x.Severity))
            .Select(g => new HealthReason(g.Key, g.Count() == 1 ? Single(g.First()) : Several(g.Key, g.Count())))
            .ToList();

        if (refreshIsUnknown)
        {
            reasons.Add(new HealthReason(FindingRules.RefreshUnknown, "Refresh state could not be read by the last import."));
        }

        // A known failure is the most useful thing to say, then missing knowledge, then the rest.
        var status = counted.Any(x => x.Severity == FindingSeverity.Critical) ? HealthStatus.Unhealthy
            : refreshIsUnknown ? HealthStatus.Unknown
            : counted.Count > 0 ? HealthStatus.Warning
            : HealthStatus.Healthy;

        return new CustomerHealth(status, reasons);
    }

    private static string Single(Finding finding) => finding.SubjectType == "model" ? $"{finding.SubjectName}: {Lower(finding.Text)}" : finding.Text;

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private static string Several(string rule, int count) => rule switch
    {
        FindingRules.RefreshFailed => $"The last refresh of {count} semantic models failed.",
        FindingRules.ScheduleOff => $"The refresh schedules of {count} semantic models are switched off.",
        FindingRules.AccessDiffers => $"Access differs from the usual on {count} workspaces.",
        _ => $"{count} findings: {FindingRules.Titles.GetValueOrDefault(rule, rule)}.",
    };
}
