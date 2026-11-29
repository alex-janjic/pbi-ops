using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Requests;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Route">The route's name on the allow-list, or the path with IDs masked when it was refused.</param>
/// <param name="Status">The HTTP status, when an answer came back.</param>
/// <param name="Reason">Why it was refused or failed.</param>
public sealed record MicrosoftRequestResponse(
    Guid Id,
    DateTimeOffset At,
    string Method,
    string Host,
    string Route,
    RequestOutcome Outcome,
    int? Status,
    int DurationMs,
    int? RetryAfterSeconds,
    string? Reason);

/// <param name="Sent">Requests that reached Microsoft.</param>
/// <param name="SentNotGet">Of those, how many were not GET.</param>
/// <param name="SentNotGetOtherThanScanner">Of those, how many were anything but the metadata scanner: changes from applied plans, embed tokens and exports. Zero on an installation that only reads.</param>
/// <param name="Refused">Requests PBI-Ops stopped before sending.</param>
public sealed record ReceiptSummaryResponse(
    int Sent,
    int SentNotGet,
    int SentNotGetOtherThanScanner,
    int Refused,
    int OverBudget,
    int Failed,
    int Replayed,
    DateTimeOffset? FirstAt,
    DateTimeOffset? LastAt);

/// <param name="Items">The newest requests first, up to the limit.</param>
public sealed record ReceiptResponse(ReceiptSummaryResponse Summary, IReadOnlyList<MicrosoftRequestResponse> Items);

public static class RequestEndpoints
{
    public const string ScannerRoute = "admin/workspaces/getInfo";
    private const int MaxItems = 500;

    public static IEndpointRouteBuilder MapRequestEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/requests", GetReceipt)
            .WithName("GetApiReceipt")
            .WithSummary("Every request PBI-Ops made, or refused to make, to Microsoft. No query strings, bodies or tokens are kept.")
            .WithTags("API receipt")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        routes.MapGet("/api/sync/runs", GetRuns)
            .WithName("GetImports")
            .WithSummary("Past imports, newest first.")
            .WithTags("Import")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return routes;
    }

    private static async Task<Ok<ReceiptResponse>> GetReceipt(
        FleetDbContext db, RequestOutcome? outcome, int? limit, CancellationToken cancellationToken)
    {
        var all = db.MicrosoftRequests.AsNoTracking();
        var sent = all.Where(x => x.Outcome == RequestOutcome.Sent);

        var summary = new ReceiptSummaryResponse(
            await sent.CountAsync(cancellationToken),
            await sent.CountAsync(x => x.Method != "GET", cancellationToken),
            await sent.CountAsync(x => x.Method != "GET" && !(x.Method == "POST" && x.Route == ScannerRoute), cancellationToken),
            await all.CountAsync(x => x.Outcome == RequestOutcome.Refused, cancellationToken),
            await all.CountAsync(x => x.Outcome == RequestOutcome.OverBudget, cancellationToken),
            await all.CountAsync(x => x.Outcome == RequestOutcome.Failed, cancellationToken),
            await all.CountAsync(x => x.Outcome == RequestOutcome.Replayed, cancellationToken),
            await all.MinAsync(x => (DateTimeOffset?)x.At, cancellationToken),
            await all.MaxAsync(x => (DateTimeOffset?)x.At, cancellationToken));

        var items = await all
            .Where(x => outcome == null || x.Outcome == outcome)
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Id)
            .Take(Math.Clamp(limit ?? 200, 1, MaxItems))
            .Select(x => new MicrosoftRequestResponse(
                x.Id, x.At, x.Method, x.Host, x.Route, x.Outcome, x.Status, x.DurationMs, x.RetryAfterSeconds, x.Reason))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new ReceiptResponse(summary, items));
    }

    private static async Task<Ok<List<SyncRunResponse>>> GetRuns(FleetDbContext db, int? limit, CancellationToken cancellationToken)
    {
        var runs = await db.SyncRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedAt)
            .Take(Math.Clamp(limit ?? 50, 1, 200))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(runs.Select(SyncEndpoints.ToResponse).ToList());
    }
}
