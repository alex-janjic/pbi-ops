using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Name">"inventory", "lineage", "access", "connections", "refresh" or "usage".</param>
/// <param name="Count">How many items the step stored.</param>
/// <param name="Detail">Why it failed or was skipped.</param>
public sealed record SyncStepResponse(string Name, StepStatus Status, int Count, string? Detail);

/// <param name="Workspaces">Workspaces read so far in this run.</param>
/// <param name="Removed">Items that were there before and were not found by this run.</param>
/// <param name="Error">Why it failed, in a sentence.</param>
public sealed record SyncRunResponse(
    Guid Id,
    SyncStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int Workspaces,
    int Reports,
    int SemanticModels,
    int Removed,
    string? Error,
    IReadOnlyList<SyncStepResponse> Steps);

/// <param name="Run">The most recent import, or null when none has run.</param>
public sealed record LatestSyncResponse(SyncRunResponse? Run);

/// <param name="LastImportedAt">When the last successful import finished.</param>
/// <param name="Customers">Customers, once a naming rule is confirmed.</param>
/// <param name="UnassignedWorkspaces">Workspaces whose names do not follow the confirmed rule.</param>
/// <param name="NamingRuleConfirmed">False until the operator has confirmed how workspace names map to customers.</param>
public sealed record EstateSummaryResponse(
    int Customers,
    int UnassignedWorkspaces,
    bool NamingRuleConfirmed,
    int Workspaces,
    int Reports,
    int PaginatedReports,
    int SemanticModels,
    int Gateways,
    int Connections,
    DateTimeOffset? LastImportedAt);

public sealed record WorkspaceCellResponse(Guid Id, string Name, int Reports, int SemanticModels);

public static class SyncEndpoints
{
    public static IEndpointRouteBuilder MapSyncEndpoints(this IEndpointRouteBuilder routes)
    {
        var sync = routes.MapGroup("/api/sync").WithTags("Import").ProducesProblem(StatusCodes.Status401Unauthorized);

        sync.MapPost("/", StartSync)
            .WithName("StartImport")
            .WithSummary("Starts an import of the capacities in scope. It runs in the background and only reads.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        sync.MapGet("/latest", GetLatest)
            .WithName("GetLatestImport")
            .WithSummary("The most recent import and how far it has got.");

        var estate = routes.MapGroup("/api/estate").WithTags("Estate").ProducesProblem(StatusCodes.Status401Unauthorized);

        estate.MapGet("/", GetSummary)
            .WithName("GetEstateSummary")
            .WithSummary("How much has been imported.");

        estate.MapGet("/workspaces", GetWorkspaces)
            .WithName("GetWorkspaces")
            .WithSummary("Every imported workspace with how much it holds, for the fleet grid.");

        return routes;
    }

    private static async Task<Results<Accepted<SyncRunResponse>, ProblemHttpResult>> StartSync(
        FleetDbContext db, SyncService service, TimeProvider time, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null)
        {
            return TypedResults.Problem(title: "Nothing is connected yet.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (connection.Scope.Count == 0)
        {
            return TypedResults.Problem(
                title: "Nothing is in scope.", detail: "Choose which capacities to read first.", statusCode: StatusCodes.Status400BadRequest);
        }

        var run = SyncRun.Start(connection.Id, time.GetUtcNow());
        db.SyncRuns.Add(run);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(title: "An import is already running.", statusCode: StatusCodes.Status409Conflict);
        }

        service.Enqueue(run.Id);
        return TypedResults.Accepted("/api/sync/latest", ToResponse(run));
    }

    internal static async Task<Ok<LatestSyncResponse>> GetLatest(FleetDbContext db, CancellationToken cancellationToken)
    {
        var run = await db.SyncRuns.AsNoTracking().OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new LatestSyncResponse(run is null ? null : ToResponse(run)));
    }

    private static async Task<Ok<EstateSummaryResponse>> GetSummary(FleetDbContext db, CancellationToken cancellationToken)
    {
        var reports = db.Reports.Where(x => x.RemovedAt == null);
        var confirmed = await db.Connections.AnyAsync(x => x.NamingRule != null, cancellationToken);
        return TypedResults.Ok(new EstateSummaryResponse(
            await db.Customers.CountAsync(cancellationToken),
            confirmed ? await db.Workspaces.CountAsync(x => x.RemovedAt == null && x.CustomerId == null, cancellationToken) : 0,
            confirmed,
            await db.Workspaces.CountAsync(x => x.RemovedAt == null, cancellationToken),
            await reports.CountAsync(cancellationToken),
            await reports.CountAsync(x => x.Kind == ReportKind.Paginated, cancellationToken),
            await db.SemanticModels.CountAsync(x => x.RemovedAt == null, cancellationToken),
            await db.Gateways.CountAsync(x => x.RemovedAt == null, cancellationToken),
            await db.DataConnections.CountAsync(x => x.RemovedAt == null, cancellationToken),
            await db.SyncRuns.Where(x => x.Status != SyncStatus.Running && x.Status != SyncStatus.Failed)
                .MaxAsync(x => x.FinishedAt, cancellationToken)));
    }

    private static async Task<Ok<List<WorkspaceCellResponse>>> GetWorkspaces(FleetDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await db.Workspaces.AsNoTracking()
            .Where(x => x.RemovedAt == null)
            .OrderBy(x => x.Name)
            .Select(x => new WorkspaceCellResponse(
                x.Id,
                x.Name,
                db.Reports.Count(r => r.WorkspaceId == x.Id && r.RemovedAt == null),
                db.SemanticModels.Count(m => m.WorkspaceId == x.Id && m.RemovedAt == null)))
            .ToListAsync(cancellationToken));

    internal static SyncRunResponse ToResponse(SyncRun run) => new(
        run.Id, run.Status, run.StartedAt, run.FinishedAt, run.Workspaces, run.Reports, run.SemanticModels, run.Removed, run.Error,
        [.. run.Steps.Select(x => new SyncStepResponse(x.Name, x.Status, x.Count, x.Detail))]);
}
