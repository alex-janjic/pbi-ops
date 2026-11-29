using PbiOps.Core.Findings;

namespace PbiOps.Core.Alerts;

/// <param name="Customer">The customer's name, when the finding concerns one.</param>
public sealed record OpenedFinding(string Rule, string? Customer, string Subject, string Text);

/// <summary>
/// Writes the messages alerts send. One import, plan or schedule run gives at
/// most one message per topic, however much it found, so a channel is told
/// once and not flooded.
/// </summary>
public static class AlertMessages
{
    /// <summary>A message lists at most this many things, and then says how many more there are.</summary>
    public const int MostLines = 10;

    /// <summary>What an import newly found wrong, one message per topic, in the order of the topics.</summary>
    public static IReadOnlyList<AlertMessage> FindingsOpened(IEnumerable<OpenedFinding> opened)
    {
        var byTopic = opened
            .Select(x => (Topic: AlertTopics.ForRule(x.Rule), Finding: x))
            .Where(x => x.Topic is not null)
            .ToLookup(x => x.Topic!, x => x.Finding);

        var messages = new List<AlertMessage>();
        foreach (var topic in AlertTopics.All.Select(x => x.Key).Where(x => byTopic.Contains(x)))
        {
            var findings = byTopic[topic].OrderBy(x => x.Customer ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Subject, StringComparer.OrdinalIgnoreCase).ToList();
            messages.Add(topic switch
            {
                AlertTopics.RefreshFailed => new AlertMessage(
                    topic,
                    findings.Count == 1 ? "A refresh failed" : $"{findings.Count} refreshes failed",
                    Listed(findings.Select(x => $"{Who(x)}{x.Subject}: {x.Text}")),
                    "/refresh"),
                AlertTopics.DataStale => new AlertMessage(
                    topic,
                    findings.Count == 1 ? "A customer's data is older than promised" : $"{findings.Count} customers' data is older than promised",
                    Listed(findings.Select(x => $"{x.Customer ?? x.Subject}: {x.Text}")),
                    "/refresh"),
                AlertTopics.ImportFailed => new AlertMessage(
                    topic,
                    "Part of the import failed",
                    Listed(findings.Select(x => $"{x.Subject}: {x.Text}")),
                    "/imports"),
                _ => Drift(findings),
            });
        }

        return messages;
    }

    private static AlertMessage Drift(List<OpenedFinding> findings)
    {
        var customers = findings.Select(x => x.Customer).Where(x => x is not null).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var title = customers switch
        {
            0 => "Something drifted from what it should be",
            1 => "A customer drifted from what it should have",
            _ => $"{customers} customers drifted from what they should have",
        };

        return new AlertMessage(
            AlertTopics.Drift,
            title,
            Listed(findings.Select(x => $"{Who(x)}{FindingRules.Titles.GetValueOrDefault(x.Rule, x.Rule)}. {x.Text}")),
            "/findings");
    }

    public static AlertMessage ImportFailed(string why) =>
        new(AlertTopics.ImportFailed, "The import failed", [why, "Nothing was removed. What PBI-Ops shows is from the import before."], "/imports");

    /// <param name="Failed">The failed steps, each as "customer: what the step did: why".</param>
    public static AlertMessage PlanFailed(Guid planId, string title, int steps, IReadOnlyList<string> failed, string? detail)
    {
        var lines = new List<string> { failed.Count == 1 ? $"1 of {steps} steps failed." : $"{failed.Count} of {steps} steps failed." };
        if (!string.IsNullOrWhiteSpace(detail)) lines.Add(detail);
        lines.AddRange(Listed(failed));
        return new AlertMessage(AlertTopics.PlanFailed, $"A plan failed: {title}", lines, $"/changes/{planId}");
    }

    public static AlertMessage ApprovalWanted(Guid planId, string title, string writer, string why) =>
        new(AlertTopics.ApprovalWanted, $"A plan waits for a second person: {title}", [$"{writer} wrote it. {why}"], $"/changes/{planId}");

    public static AlertMessage Test(string alertName, string who) =>
        new(AlertTopics.Test, "A test from PBI-Ops", [$"{who} sent this to check that \"{alertName}\" arrives. Nothing is wrong."], "/alerts");

    private static string Who(OpenedFinding finding) => finding.Customer is { } customer ? $"{customer}, " : "";

    private static List<string> Listed(IEnumerable<string> lines)
    {
        var all = lines.ToList();
        if (all.Count <= MostLines) return all;
        var shown = all.Take(MostLines - 1).ToList();
        shown.Add($"And {all.Count - shown.Count} more.");
        return shown;
    }
}
