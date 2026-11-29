using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Data;
using PbiOps.Data.Changes;
using PbiOps.Server.Auth;
using PbiOps.Server.Changes;

namespace PbiOps.Server.Api;

/* Publishing from a pipeline: upload a release, write a rollout of it, start it and follow it. Signed in with an API key. */

/// <param name="Pending">Steps not carried out yet.</param>
/// <param name="Customers">How many customers the plan reaches.</param>
/// <param name="Notes">What was left out or assumed when the plan was written, and what the checks before a rollout found.</param>
/// <param name="Locked">True when this connection's estate cannot be changed, so the plan can only be read.</param>
/// <param name="LockReason">Why it is locked, or why this plan stays locked although the connection is open.</param>
/// <param name="CanApply">True when the plan can be started now.</param>
/// <param name="CanContinue">True when a paused or failed plan can go on. Continuing is left to a person in PBI-Ops.</param>
/// <param name="ConfirmationText">What must be sent as "confirm" to apply this plan in a real estate: the workspace it changes, or "N workspaces". Null where none is asked for.</param>
public sealed record HostPlanResponse(
    Guid Id, PlanKind Kind, string Title, PlanStatus Status, string CreatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string? Detail,
    int Steps, int Done, int Failed, int Skipped, int Pending, int Waves, int Customers,
    IReadOnlyList<string> Notes, bool Locked, string? LockReason, bool CanApply, bool CanContinue, string? ConfirmationText);

/// <param name="ReleaseId">Required. The release to publish.</param>
/// <param name="Environment">The environment it goes to, by name. Required when customers live in more than one.</param>
/// <param name="Customer">One customer, by name or ID. Leave out for every customer the target names.</param>
/// <param name="Target">Who gets it: CustomersWithIt (the default), EveryCustomer, or CustomersThatShouldHaveIt.</param>
/// <param name="FirstWave">How many customers get it first. Defaults to 1.</param>
/// <param name="WaveSize">How many customers are in each later wave. Defaults to 25.</param>
/// <param name="PauseAfterFirstWave">True to stop after the first wave until a person continues it in PBI-Ops.</param>
/// <param name="Apply">True to start the plan as soon as it is written. Otherwise it waits, written down, for someone to apply it.</param>
/// <param name="Confirm">With Apply in a real estate: the plan's confirmation text, the workspace it changes or "N workspaces".</param>
public sealed record HostRolloutRequest(
    Guid? ReleaseId, string? Environment = null, string? Customer = null, RolloutTarget? Target = null,
    int? FirstWave = null, int? WaveSize = null, bool? PauseAfterFirstWave = null, bool? Apply = null, string? Confirm = null);

/// <param name="Plan">The rollout as written, and as started when it was applied.</param>
/// <param name="Applied">True when the plan was started.</param>
/// <param name="NotApplied">Why it was not started although that was asked for. The plan is written all the same, and can be applied later.</param>
public sealed record HostRolloutResponse(HostPlanResponse Plan, bool Applied, string? NotApplied);

/// <param name="Confirm">In a real estate: the plan's confirmation text, the workspace it changes or "N workspaces".</param>
public sealed record HostApplyRequest(string? Confirm);

internal static class HostPublishingEndpoints
{
    public static void MapHostPublishing(this RouteGroupBuilder api)
    {
        api.MapGet("/releases", (string? name, CatalogKind? kind, FleetDbContext db, IConfiguration configuration, CancellationToken cancellationToken) =>
                ReleaseEndpoints.GetReleases(name, kind, db, configuration, cancellationToken))
            .WithName("HostGetReleases")
            .WithSummary("The uploaded releases, newest first. With a name, only that item's.");

        api.MapPost("/releases", UploadRelease)
            .WithName("HostUploadRelease")
            .WithSummary("Uploads a report file as a new release of a catalog item. Nothing is published: a release only goes out through a plan. Needs a key that may manage.")
            .WithDescription("The request body is the file itself, a .rdl or a .pbix, sent as application/octet-stream. Give the file's name as fileName; "
                + "name is the catalog item, and defaults to the file name without its extension. Without a version the next free whole number is taken.")
            .Accepts<IFormFile>("application/octet-stream")
            .RequireAuthorization(ApiKeyAuthentication.HostManage)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        api.MapGet("/releases/{id:guid}", (Guid id, Guid? since, string? environment, FleetDbContext db, ReleaseReviewService reviews, CancellationToken cancellationToken) =>
                ReleaseEndpoints.GetRelease(id, since, environment, db, reviews, cancellationToken))
            .WithName("HostGetRelease")
            .WithSummary("One release: what its file holds, what changed since the one before, and what was checked before a rollout.")
            .WithDescription("The checks inform and never block. Everything is read from the uploaded file and the last import; Power BI is not asked.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/rollouts", Rollout)
            .WithName("HostStartRollout")
            .WithSummary("Writes a rollout of a release, and with apply set starts it. Needs a key that may manage.")
            .WithDescription("The plan is written whether or not it can be started; when apply was asked and the plan could not be started, "
                + "notApplied says why and the plan waits to be applied. A rollout that pauses after its first wave is continued by a person in PBI-Ops.")
            .RequireAuthorization(ApiKeyAuthentication.HostManage)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/plans/{id:guid}", GetPlan)
            .WithName("HostGetPlan")
            .WithSummary("A plan and how far it has got.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/plans/{id:guid}/apply", ApplyPlan)
            .WithName("HostApplyPlan")
            .WithSummary("Starts a plan that has been written. Needs a key that may manage. Refused with 423 on a read-only connection.")
            .WithDescription("No body is needed on the demo fleet. In a real estate send the plan's confirmation text: { \"confirm\": \"...\" }.")
            .RequireAuthorization(ApiKeyAuthentication.HostManage)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked);
    }

    private static Task<Results<Created<ReleaseResponse>, ValidationProblem, ProblemHttpResult>> UploadRelease(
        string? name, string? version, string? fileName, HttpRequest http, ClaimsPrincipal user, FleetDbContext db,
        IConfiguration configuration, TimeProvider time, ILogger<HostPlanResponse> logger, CancellationToken cancellationToken) =>
        ReleaseEndpoints.UploadAsync(
            name, version, fileName, http, user.FindFirstValue(ClaimTypes.Email) ?? "unknown", id => $"/api/v1/releases/{id}",
            db, configuration, time, logger, cancellationToken);

    private static async Task<Results<Created<HostRolloutResponse>, ValidationProblem, ProblemHttpResult>> Rollout(
        HostRolloutRequest request, ClaimsPrincipal user, FleetDbContext db, PlanFactsReader reader, IFleetWriterFactory writers,
        ReleaseReviewService reviews, FleetAlerts alerts, PlanStarter starter, TimeProvider time, ILogger<HostPlanResponse> logger, CancellationToken cancellationToken)
    {
        if (request.ReleaseId is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["releaseId"] = ["Say which release to roll out."] });
        }

        Guid? customerId = null;
        if (!string.IsNullOrWhiteSpace(request.Customer))
        {
            if (await HostApiEndpoints.Find(db, request.Customer.Trim(), cancellationToken) is not { } customer)
            {
                return TypedResults.Problem(title: "No such customer.", statusCode: StatusCodes.Status404NotFound);
            }

            customerId = customer.Id;
        }

        var written = await PlanEndpoints.WriteAsync(
            new CreatePlanRequest(
                PlanKind.Rollout, null, customerId,
                new RolloutPlanRequest(request.ReleaseId, request.Target, request.FirstWave, request.WaveSize, request.PauseAfterFirstWave, request.Environment)),
            user.FindFirstValue(ClaimTypes.Email) ?? "unknown", db, reader, writers, reviews, alerts, time, logger, cancellationToken);
        if (written.Invalid is { } invalid) return invalid;
        if (written.Problem is { } problem) return problem;

        var plan = written.Plan!;
        var location = $"/api/v1/plans/{plan.Plan.Id}";
        if (request.Apply != true) return TypedResults.Created(location, new HostRolloutResponse(ToHost(plan), false, null));

        var started = await starter.StartAsync(plan.Plan.Id, new ApplyPlanRequest(null, request.Confirm), start: true, cancellationToken);
        if (!started.Started)
        {
            return TypedResults.Created(location, new HostRolloutResponse(ToHost(plan), false, Sentence(started)));
        }

        var now = await PlanEndpoints.ToResponse(db, started.Plan!, started.Connection!, writers, cancellationToken);
        return TypedResults.Created(location, new HostRolloutResponse(ToHost(now), true, null));
    }

    private static async Task<Results<Ok<HostPlanResponse>, ProblemHttpResult>> GetPlan(
        Guid id, FleetDbContext db, IFleetWriterFactory writers, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.AsNoTracking().Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return TypedResults.Problem(title: "No such plan.", statusCode: StatusCodes.Status404NotFound);
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);
        return TypedResults.Ok(ToHost(await PlanEndpoints.ToResponse(db, plan, connection, writers, cancellationToken)));
    }

    private static async Task<Results<Accepted<HostPlanResponse>, ProblemHttpResult>> ApplyPlan(
        Guid id, HttpRequest http, FleetDbContext db, IFleetWriterFactory writers, PlanStarter starter, CancellationToken cancellationToken)
    {
        // The body is optional: in the demo fleet nothing needs to be confirmed.
        HostApplyRequest? request = null;
        if (http.HasJsonContentType() && http.ContentLength is not 0)
        {
            try
            {
                request = await http.ReadFromJsonAsync<HostApplyRequest>(cancellationToken);
            }
            catch (System.Text.Json.JsonException)
            {
                return TypedResults.Problem(title: "The request body is not valid JSON.", statusCode: StatusCodes.Status400BadRequest);
            }
        }

        var started = await starter.StartAsync(id, new ApplyPlanRequest(null, request?.Confirm), start: true, cancellationToken);
        if (!started.Started) return TypedResults.Problem(title: started.Title, detail: started.Detail, statusCode: started.Status);
        return TypedResults.Accepted(
            $"/api/v1/plans/{id}", ToHost(await PlanEndpoints.ToResponse(db, started.Plan!, started.Connection!, writers, cancellationToken)));
    }

    private static string Sentence(PlanStart refused) => refused.Detail is null ? refused.Title! : $"{refused.Title} {refused.Detail}";

    private static HostPlanResponse ToHost(PlanResponse plan)
    {
        var summary = plan.Plan;
        return new HostPlanResponse(
            summary.Id, summary.Kind, summary.Title, summary.Status, summary.CreatedBy, summary.CreatedAt,
            summary.StartedAt, summary.FinishedAt, summary.Detail,
            summary.Steps, summary.Done, summary.Failed, summary.Skipped,
            summary.Steps - summary.Done - summary.Failed - summary.Skipped,
            summary.Waves,
            plan.Steps.Select(x => x.CustomerName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            plan.Notes,
            plan.Locked || plan.Refusal is not null,
            plan.Locked ? plan.LockReason : plan.Refusal,
            plan.CanApply,
            plan.CanContinue,
            plan.ConfirmationText);
    }
}
