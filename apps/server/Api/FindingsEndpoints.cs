using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Findings;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Key">Identifies the finding across imports; used to dismiss and restore it.</param>
/// <param name="Rule">The rule that raised it.</param>
/// <param name="Title">What the rule is called.</param>
/// <param name="SubjectType">"customer", "workspace", "model", "connection", "data-source", "gateway" or "fleet".</param>
/// <param name="Customer">The customer it concerns, when there is exactly one.</param>
/// <param name="PortalUrl">Where to open the item in Power BI, when it has a page there.</param>
/// <param name="DismissedAt">When an operator dismissed it. Null while it is open.</param>
public sealed record FindingResponse(
    string Key, string Rule, string Title, FindingSeverity Severity, string SubjectType, string SubjectName,
    CustomerRefResponse? Customer, string Text, string? PortalUrl, DateTimeOffset? DismissedAt);

/// <param name="Open">Findings of this rule that have not been dismissed.</param>
public sealed record FindingRuleResponse(string Rule, string Title, FindingSeverity Severity, int Open);

/// <param name="Critical">Open findings where something is broken for a customer.</param>
/// <param name="Warning">Open findings where something is off or cannot be told.</param>
/// <param name="Info">Open findings that are worth knowing and do not affect health.</param>
/// <param name="Dismissed">Findings an operator dismissed. They are listed, and do not count toward health.</param>
/// <param name="Rules">Every rule with at least one finding, worst first.</param>
/// <param name="Findings">Every finding, open ones first, worst first.</param>
public sealed record FindingsResponse(
    int Critical, int Warning, int Info, int Dismissed,
    IReadOnlyList<FindingRuleResponse> Rules, IReadOnlyList<FindingResponse> Findings);

/// <param name="Dismissed">True to dismiss the finding, false to bring it back.</param>
public sealed record FindingDismissalRequest(string? Key, bool? Dismissed);

public static class FindingsEndpoints
{
    private const string Portal = "https://app.powerbi.com";

    public static IEndpointRouteBuilder MapFindingsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/findings").WithTags("Findings").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetFindings)
            .WithName("GetFindings")
            .WithSummary("Everything that needs attention across the fleet, each with its reason. A customer's health is the roll-up of these.");

        group.MapPut("/dismissal", Dismiss)
            .WithName("DismissFinding")
            .WithSummary("Dismisses a finding, or brings it back. A dismissed finding no longer counts toward a customer's health.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<Ok<FindingsResponse>> GetFindings(FindingsReader reader, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(cancellationToken);
        var facts = snapshot.Facts;
        var workspaceOfModel = facts.Models.ToDictionary(x => x.Id.ToString(), x => x.WorkspaceId);
        var subscriptions = facts.Subscriptions.ToDictionary(x => x.Id.ToString());

        string? PortalUrl(Finding finding) => finding.SubjectType switch
        {
            "workspace" => $"{Portal}/groups/{finding.SubjectId}",
            "model" when workspaceOfModel.TryGetValue(finding.SubjectId, out var workspaceId) => $"{Portal}/groups/{workspaceId}/datasets/{finding.SubjectId}/details",
            // A subscription is managed from the report it sends.
            "subscription" when subscriptions.TryGetValue(finding.SubjectId, out var subscription) =>
                $"{Portal}/groups/{subscription.WorkspaceId}/{(subscription.Paginated ? "rdlreports" : "reports")}/{subscription.ReportId}",
            _ => null,
        };

        var findings = snapshot.All
            .Select(x => new FindingResponse(
                x.Key, x.Rule, FindingRules.Titles[x.Rule], x.Severity, x.SubjectType, x.SubjectName,
                x.CustomerId is { } id && facts.Customers.TryGetValue(id, out var name) ? new CustomerRefResponse(id, name) : null,
                x.Text, PortalUrl(x), snapshot.Dismissed.TryGetValue(x.Key, out var at) ? at : null))
            .OrderBy(x => x.DismissedAt is null ? 0 : 1).ThenBy(x => x.Severity).ThenBy(x => x.Title)
            .ThenBy(x => x.Customer?.Name ?? x.SubjectName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SubjectName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var open = findings.Where(x => x.DismissedAt is null).ToList();

        return TypedResults.Ok(new FindingsResponse(
            open.Count(x => x.Severity == FindingSeverity.Critical),
            open.Count(x => x.Severity == FindingSeverity.Warning),
            open.Count(x => x.Severity == FindingSeverity.Info),
            findings.Count - open.Count,
            [.. findings.GroupBy(x => x.Rule)
                .Select(g => new FindingRuleResponse(g.Key, g.First().Title, g.First().Severity, g.Count(x => x.DismissedAt is null)))
                .OrderBy(x => x.Severity).ThenBy(x => x.Title)],
            findings));
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> Dismiss(
        FindingDismissalRequest request, FindingsReader reader, FleetDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Key) || request.Key.Length > FindingDismissal.MaximumKeyLength || request.Dismissed is not { } dismissed)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["key"] = ["Say which finding, and whether to dismiss it or bring it back."] });
        }

        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

        var existing = await db.FindingDismissals.SingleOrDefaultAsync(x => x.ConnectionId == connection.Id && x.Key == request.Key, cancellationToken);

        if (!dismissed)
        {
            if (existing is not null) db.FindingDismissals.Remove(existing);
        }
        else if (existing is null)
        {
            // Only something that is on the list can be dismissed; a made-up key is not stored.
            var snapshot = await reader.ReadAsync(cancellationToken);
            if (!snapshot.All.Any(x => x.Key == request.Key))
            {
                return TypedResults.Problem(title: "No such finding.", statusCode: StatusCodes.Status404NotFound);
            }

            db.FindingDismissals.Add(FindingDismissal.Create(connection.Id, request.Key, time.GetUtcNow()));
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
