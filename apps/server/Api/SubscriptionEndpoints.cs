using Microsoft.AspNetCore.Http.HttpResults;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Customer">The customer the report belongs to, when its workspace follows the naming rule.</param>
/// <param name="Owner">Who set it up. Power BI sends it as this person.</param>
/// <param name="OwnerHasAccess">Whether the owner is listed by name with access to the report's workspace. Access through a group is not seen.</param>
/// <param name="Frequency">How often, as Power BI says it, for example "Monthly".</param>
/// <param name="Format">The file it attaches, for example "PDF". Null when it sends a link only.</param>
/// <param name="ReadAt">When its owner's subscriptions were last read.</param>
/// <param name="PortalUrl">The report in Power BI, where its subscriptions are managed.</param>
public sealed record SubscriptionResponse(
    Guid Id, string Title, Guid ReportId, string Report, ReportKind ReportKind, string Workspace, CustomerRefResponse? Customer,
    string Owner, bool OwnerHasAccess, bool Enabled, string? Frequency, string? Format, DateTimeOffset? EndsAt, DateTimeOffset ReadAt,
    SubscriptionState State, string PortalUrl);

/// <param name="People">People whose subscriptions are read: those listed by name with access to a workspace in scope, and owners of subscriptions read before.</param>
/// <param name="PeopleRead">How many of them have been read at least once.</param>
/// <param name="LastReadAt">When someone's subscriptions were last read. Null until any have been.</param>
/// <param name="EndingSoonDays">A subscription that ends within this many days is said to be ending.</param>
public sealed record FleetSubscriptionsResponse(
    int People, int PeopleRead, DateTimeOffset? LastReadAt, int EndingSoonDays, IReadOnlyList<SubscriptionResponse> Subscriptions);

/// <summary>The Power BI subscriptions on the fleet's reports, as the imports read them. PBI-Ops never creates, changes or sends one.</summary>
public static class SubscriptionEndpoints
{
    private const string Portal = "https://app.powerbi.com";

    public static IEndpointRouteBuilder MapSubscriptionEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/subscriptions", async Task<Ok<FleetSubscriptionsResponse>> (SubscriptionReader reader, CancellationToken cancellationToken) =>
            {
                var reading = await reader.ReadingAsync(cancellationToken);
                var rows = await reader.ReadAsync(cancellationToken);
                return TypedResults.Ok(new FleetSubscriptionsResponse(
                    reading.People, reading.Read, reading.LastReadAt, SubscriptionRules.EndingSoonDays,
                    [
                        .. rows.Select(x => new SubscriptionResponse(
                            x.Id, x.Title, x.ReportId, x.Report, x.ReportKind, x.Workspace,
                            x.CustomerId is { } id && x.Customer is { } name ? new CustomerRefResponse(id, name) : null,
                            x.Owner, x.OwnerHasAccess, x.Enabled, x.Frequency, x.Format, x.EndsAt, x.ReadAt, x.State,
                            $"{Portal}/groups/{x.WorkspaceId}/{(x.ReportKind == ReportKind.Paginated ? "rdlreports" : "reports")}/{x.ReportId}")),
                    ]));
            })
            .WithTags("Subscriptions")
            .WithName("GetSubscriptions")
            .WithSummary("The email subscriptions people set up in Power BI on the fleet's reports, with where each stands. Read with each import; nothing here changes Power BI.")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return routes;
    }
}
