using Microsoft.AspNetCore.Http.HttpResults;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <summary>How often reports are opened, over the last four weeks. Counts only: nobody who opened a report is stored.</summary>
public static class UsageEndpoints
{
    public static IEndpointRouteBuilder MapUsageEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/usage", async Task<Ok<FleetUsage>> (UsageReader usage, CancellationToken cancellationToken) =>
                TypedResults.Ok(await usage.FleetAsync(cancellationToken)))
            .WithTags("Usage")
            .WithName("GetUsage")
            .WithSummary("How often reports were opened in the last four weeks, per day, per customer and per standard report.")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        routes.MapGet("/api/customers/{id:guid}/usage", async Task<Results<Ok<OneCustomerUsage>, NotFound>> (Guid id, UsageReader usage, CancellationToken cancellationToken) =>
                await usage.CustomerAsync(id, cancellationToken) is { } found ? TypedResults.Ok(found) : TypedResults.NotFound())
            .WithTags("Usage")
            .WithName("GetCustomerUsage")
            .WithSummary("How often each of one customer's reports was opened in the last four weeks.")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return routes;
    }
}
