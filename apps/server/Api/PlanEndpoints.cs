using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Alerts;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Data;
using PbiOps.Data.Changes;
using PbiOps.Server.Changes;

namespace PbiOps.Server.Api;

/// <param name="Ordinal">Its place in the plan, from 1.</param>
/// <param name="Wave">The wave it belongs to, from 1.</param>
/// <param name="Customer">The customer it is for, when that customer exists.</param>
/// <param name="CustomerName">The customer's name as written in the plan, also when the customer does not exist yet or any more.</param>
/// <param name="Action">What it does, as a code: "create-workspace", "publish-item" and so on.</param>
/// <param name="Target">What kind of thing it acts on: "workspace", "access", "connection", "report" or "model".</param>
/// <param name="Destructive">True when it removes something.</param>
/// <param name="Summary">The change in a sentence.</param>
/// <param name="Error">Why it failed or was skipped.</param>
public sealed record PlanStepResponse(
    int Ordinal, int Wave, CustomerRefResponse? Customer, string? CustomerName, string Action, string Target, bool Destructive,
    string Summary, ChangeStepStatus Status, int Attempts, string? Error, DateTimeOffset? FinishedAt);

/// <param name="Detail">Why it is paused or failed.</param>
/// <param name="Steps">How many steps the plan has.</param>
/// <param name="Done">Steps carried out.</param>
/// <param name="Failed">Steps that failed.</param>
/// <param name="Skipped">Steps not attempted because an earlier one failed or the plan was cancelled.</param>
public sealed record PlanSummaryResponse(
    Guid Id, PlanKind Kind, string Title, PlanStatus Status, DateTimeOffset CreatedAt, string CreatedBy,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string? Detail, int Steps, int Done, int Failed, int Skipped, int Waves);

/// <param name="Notes">What was left out or assumed when the plan was written.</param>
/// <param name="Destructive">How many steps remove something.</param>
/// <param name="Locked">True when this connection's estate cannot be changed, so the plan can only be read.</param>
/// <param name="LockReason">Why it is locked.</param>
/// <param name="Limit">When changes are open but not for everything: what they are limited to.</param>
/// <param name="Refusal">Why this plan stays locked although the connection is open, for example because it acts in a workspace that may not be changed.</param>
/// <param name="ConfirmationText">What must be sent as "confirm" to apply or continue this plan: the name of the workspace it changes, or "N workspaces" when it changes several. Null where none is asked for.</param>
/// <param name="Real">True when applying changes Power BI itself and not the demo fleet.</param>
/// <param name="CredentialsFor">The connections this plan still has to create in a real estate. Each needs a credential when the plan is applied or continued.</param>
/// <param name="CanApply">True when the plan can be started now.</param>
/// <param name="CanContinue">True when a paused or failed plan can go on.</param>
/// <param name="CanCancel">True when the plan can be stopped.</param>
/// <param name="CanDelete">True when the plan has changed nothing and can be thrown away.</param>
/// <param name="Rollback">For a rollout: whether it can be rolled back, and what it published. Null for other kinds of plan.</param>
public sealed record PlanResponse(
    PlanSummaryResponse Plan, IReadOnlyList<string> Notes, int Destructive, bool Locked, string? LockReason,
    bool CanApply, bool CanContinue, bool CanCancel, bool CanDelete, IReadOnlyList<PlanStepResponse> Steps,
    string? Limit = null, string? Refusal = null, string? ConfirmationText = null, bool Real = false,
    IReadOnlyList<string>? CredentialsFor = null, PlanRollbackResponse? Rollback = null, PlanApprovalResponse? Approval = null);

/// <summary>Whether a plan needs a second person before it is applied, and whether it has one.</summary>
/// <param name="Why">Why it needs one, in a sentence.</param>
/// <param name="Waiting">True while it may not be applied because nobody else has approved it.</param>
public sealed record PlanApprovalResponse(string Why, bool Waiting, string? ApprovedBy, DateTimeOffset? ApprovedAt);

/// <summary>What a rollout published, and whether a plan can take it back.</summary>
/// <param name="Possible">True when a rollback plan can be written for it.</param>
/// <param name="Why">Why not, when it cannot.</param>
/// <param name="Published">How many customers the rollout published to.</param>
public sealed record PlanRollbackResponse(
    bool Possible, string? Why, string ItemName, Core.Catalog.CatalogKind Kind, Guid ReleaseId, string Version, int Published);

/// <param name="Locked">True when this connection's estate cannot be changed.</param>
/// <param name="Limit">When changes are open but not for everything: what they are limited to.</param>
/// <param name="Real">True when applying changes Power BI itself and not the demo fleet.</param>
public sealed record PlanListResponse(bool Locked, string? LockReason, IReadOnlyList<PlanSummaryResponse> Plans, string? Limit = null, bool Real = false);

/// <param name="NamePattern">The ending of the connection's name, which says which connection is meant.</param>
/// <param name="Path">Where it points.</param>
public sealed record ConnectionPathRequest(string? NamePattern, string? Path);

/// <param name="Name">The customer's name, as it appears in workspace names.</param>
/// <param name="CapacityId">The capacity the workspaces go on. May be left out when exactly one is in scope.</param>
/// <param name="Prefix">The start of the workspace name. May be left out when the naming rule has exactly one.</param>
/// <param name="Connections">Where connections point, for those set by hand.</param>
/// <param name="WithConnections">False to create no connections. Defaults to true.</param>
/// <param name="Access">Which of the usual grants the new workspaces get, by principal ID. Leave out for all of them; send an empty list for none.</param>
/// <param name="AddAccess">Who else is given access. This is how access is stated for a first customer, when there is no fleet to learn it from.</param>
/// <param name="Packs">The packs the customer is given, by ID. Their reports are published with the standard ones, and the customer is recorded as having them when the plan is applied.</param>
public sealed record OnboardPlanRequest(
    string? Name, Guid? CapacityId, string? Prefix, IReadOnlyList<ConnectionPathRequest>? Connections,
    bool? WithConnections = null, IReadOnlyList<string>? Access = null, IReadOnlyList<NamedGrantRequest>? AddAccess = null,
    IReadOnlyList<Guid>? Packs = null);

/// <param name="Principal">A user's email address, or the object ID of a user, a group or an application.</param>
/// <param name="Kind">User, Group or App. Defaults to User.</param>
/// <param name="Role">Admin, Member, Contributor or Viewer. Defaults to Admin.</param>
public sealed record NamedGrantRequest(string? Principal, Core.Fleet.PrincipalKind? Kind = null, string? Role = null);

/// <param name="ReleaseId">The release to publish.</param>
/// <param name="Target">Who gets it: only customers that have the item, every customer, or the customers that should have it (everyone for a standard item, those given its pack otherwise). Defaults to those that have it.</param>
/// <param name="FirstWave">How many customers get it first. Defaults to 1.</param>
/// <param name="WaveSize">How many customers are in each later wave. Defaults to 25.</param>
/// <param name="PauseAfterFirstWave">True to stop after the first wave until an operator continues.</param>
/// <param name="Environment">The environment it goes to, by name. Required when customers live in more than one: a release goes to one environment at a time.</param>
public sealed record RolloutPlanRequest(
    Guid? ReleaseId, RolloutTarget? Target, int? FirstWave, int? WaveSize, bool? PauseAfterFirstWave, string? Environment = null);

/// <param name="Rules">Which kinds of finding to act on, by rule code. Empty for every kind that can be repaired.</param>
public sealed record RepairPlanRequest(IReadOnlyList<string>? Rules);

/// <param name="IncludePaginated">True to point every paginated report at its connection too.</param>
public sealed record RebindPlanRequest(bool? IncludePaginated);

/// <param name="PlanId">The rollout to take back. It must be over: succeeded, or cancelled.</param>
/// <param name="FallbackReleaseId">The release to publish where what was there before is not known, because no plan published it. Leave out to leave those customers as they are.</param>
/// <param name="RemoveAdded">True to remove the report from customers that got it for the first time through the rollout. Defaults to leaving it.</param>
public sealed record RollbackPlanRequest(Guid? PlanId, Guid? FallbackReleaseId = null, bool? RemoveAdded = null);

/// <param name="Kind">Required. What the plan is for.</param>
/// <param name="Onboard">For Onboard: the new customer.</param>
/// <param name="CustomerId">For Offboard: the customer to remove. For Repair, Rebind and Rollout: one customer, or null for the whole fleet.</param>
/// <param name="Rollout">For Rollout: the release and how it goes out.</param>
/// <param name="Repair">For Repair: which findings to act on.</param>
/// <param name="Rebind">For Rebind: what to point at its connection.</param>
/// <param name="Rollback">For Rollback: the rollout to take back, and what to do where the earlier copy is not known.</param>
public sealed record CreatePlanRequest(
    PlanKind? Kind, OnboardPlanRequest? Onboard, Guid? CustomerId, RolloutPlanRequest? Rollout = null,
    RepairPlanRequest? Repair = null, RebindPlanRequest? Rebind = null, RollbackPlanRequest? Rollback = null);

/// <param name="ConnectionName">The connection the plan creates.</param>
public sealed record ConnectionCredentialRequest(string? ConnectionName, string? Username, string? Password);

/// <param name="Credentials">Credentials for the connections the plan creates. Used for this run and never stored.</param>
/// <param name="Confirm">The plan's confirmation text, where it has one.</param>
public sealed record ApplyPlanRequest(IReadOnlyList<ConnectionCredentialRequest>? Credentials, string? Confirm = null);

/// <param name="PrincipalId">What to send to choose this grant.</param>
public sealed record PlanGrantResponse(string PrincipalId, string DisplayName, string Kind, string Role);

public sealed record PlanCapacityResponse(Guid Id, string Name);

/// <param name="NamePattern">What follows the workspace name in the connection's name.</param>
/// <param name="PathTemplate">Where such connections point, with "{customer}" where the customer's name goes. Null when no common shape was found.</param>
/// <param name="Customers">How many customers have a connection like this.</param>
public sealed record ConnectionTemplateResponse(
    string NamePattern, string Type, string? Gateway, string? CredentialType, string? PathTemplate, int Customers);

/// <param name="NamingRuleConfirmed">False until the naming rule is confirmed; a customer cannot be onboarded before that.</param>
/// <param name="Prefixes">The starts a workspace name may have.</param>
/// <param name="Capacities">The capacities in scope.</param>
/// <param name="Connections">How customers' connections are usually made.</param>
/// <param name="UsualAccess">The grants most workspaces share, which a new workspace gets.</param>
/// <param name="Grants">The same grants, each with the ID to choose it by.</param>
/// <param name="Limit">When changes are open but not for everything: what they are limited to.</param>
/// <param name="Real">True when applying changes Power BI itself and not the demo fleet.</param>
/// <param name="StandardReports">How many standard reports there are.</param>
/// <param name="ReleasedReports">How many of them have a release that can be published.</param>
/// <param name="Customers">How many customers there are. With none, a new customer is the first and has nobody to be set up like.</param>
/// <param name="Packs">The packs a new customer can be given.</param>
public sealed record PlanOptionsResponse(
    bool Locked, string? LockReason, bool NamingRuleConfirmed, IReadOnlyList<string> Prefixes,
    IReadOnlyList<PlanCapacityResponse> Capacities, IReadOnlyList<ConnectionTemplateResponse> Connections,
    IReadOnlyList<string> UsualAccess, int StandardReports, int ReleasedReports,
    IReadOnlyList<PlanGrantResponse>? Grants = null, string? Limit = null, bool Real = false, int Customers = 0,
    IReadOnlyList<PlanPackResponse>? Packs = null);

/// <param name="Reports">How many reports the pack adds to the standard ones.</param>
/// <param name="ReleasedReports">How many of them have a release that can be published.</param>
public sealed record PlanPackResponse(Guid Id, string Name, int Reports, int ReleasedReports);

/// <param name="Subject">What the right is on: a capacity, a workspace or several, a gateway, the tenant.</param>
/// <param name="What">What the plan does there.</param>
/// <param name="Status">Ok: it has the right, as far as can be read. Missing: it does not, and the step would fail. Unknown: it cannot be told from outside.</param>
/// <param name="Detail">Why, in sentences an operator can act on.</param>
public sealed record RightCheckResponse(string Subject, string What, RightStatus Status, string Detail);

/// <param name="CheckedAs">Who PBI-Ops signs in as.</param>
/// <param name="Checks">One line for each right the plan's remaining steps need, worst first.</param>
public sealed record PlanRightsResponse(string CheckedAs, DateTimeOffset CheckedAt, IReadOnlyList<RightCheckResponse> Checks);

public static class PlanEndpoints
{
    // Declaring the body would make the route refuse a request without one, and most plans are started without.
    private const string CredentialsBody =
        "No body is needed on the demo fleet. A plan that creates connections may be sent their credentials as JSON: "
        + "{ \"credentials\": [{ \"connectionName\": \"...\", \"username\": \"...\", \"password\": \"...\" }] }. "
        + "They are used for this run and never stored. Where the plan has a confirmation text, send it too: { \"confirm\": \"...\" }.";

    public static IEndpointRouteBuilder MapPlanEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/plans").WithTags("Changes").ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/", GetPlans)
            .WithName("GetPlans")
            .WithSummary("Every plan, newest first, and whether this connection's estate can be changed at all.");

        group.MapGet("/options", GetOptions)
            .WithName("GetPlanOptions")
            .WithSummary("What a new customer would be given, worked out from how the fleet is set up.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", CreatePlan)
            .WithName("CreatePlan")
            .WithSummary("Writes a plan down, step by step. Nothing is changed: the plan is the preview.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}", GetPlan)
            .WithName("GetPlan")
            .WithSummary("A plan with every step and how far it has got.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", DeletePlan)
            .WithName("DeletePlan")
            .WithSummary("Throws away a plan that has changed nothing.")
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/apply", ApplyPlan)
            .WithName("ApplyPlan")
            .WithSummary("Starts carrying a plan out. On a real connection the plan's confirmation text must be sent. Refused with 423 on a read-only connection.")
            .WithDescription(CredentialsBody)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked);

        group.MapPost("/{id:guid}/approve", ApprovePlan)
            .WithName("ApprovePlan")
            .WithSummary("Approves a plan as the second person, so it can be applied. Its writer cannot. Nothing is changed.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/continue", ContinuePlan)
            .WithName("ContinuePlan")
            .WithSummary("Goes on with a paused or failed plan. Failed and skipped steps are tried again.")
            .WithDescription(CredentialsBody)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked);

        group.MapPost("/{id:guid}/cancel", CancelPlan)
            .WithName("CancelPlan")
            .WithSummary("Stops a plan. Steps already carried out stay as they are.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/rights", CheckRights)
            .WithName("CheckPlanRights")
            .WithSummary("Checks whether the identity PBI-Ops signs in as has the rights the plan's remaining steps need. It reads from Power BI and changes nothing.")
            // It changes nothing, so whoever can read a plan can ask.
            .WithMetadata(new Auth.OpenToViewersAttribute())
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked);

        return routes;
    }

    private static async Task<Results<Ok<PlanRightsResponse>, ProblemHttpResult>> CheckRights(
        Guid id, FleetDbContext db, IFleetWriterFactory writers, RightsService rights, TimeProvider time, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.AsNoTracking().Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return NoSuchPlan();
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);

        // Where no plan can be applied there is nothing to check, and nothing is asked of Power BI.
        var gate = writers.LockFor(connection);
        if (gate.Locked)
        {
            return TypedResults.Problem(title: "Applying changes is locked.", detail: gate.Reason, statusCode: StatusCodes.Status423Locked);
        }

        var left = plan.Steps.Where(x => x.Status != ChangeStepStatus.Done).OrderBy(x => x.Ordinal).Select(x => x.Operation).ToList();
        if (left.Count == 0 || plan.Status is PlanStatus.Succeeded or PlanStatus.Cancelled)
        {
            return TypedResults.Problem(
                title: "There is nothing left to check.",
                detail: $"The plan is {plan.Status.ToString().ToLowerInvariant()}{(left.Count == 0 ? " and has no step left to carry out" : "")}.",
                statusCode: StatusCodes.Status409Conflict);
        }

        if (await writers.RefusalAsync(connection, left, cancellationToken) is { } refusal)
        {
            return TypedResults.Problem(title: "This plan stays locked.", detail: refusal, statusCode: StatusCodes.Status423Locked);
        }

        var (identity, checks) = await rights.CheckAsync(db, connection, left, cancellationToken);
        return TypedResults.Ok(new PlanRightsResponse(
            identity.Say(), time.GetUtcNow(), [.. checks.Select(x => new RightCheckResponse(x.Subject, x.What, x.Status, x.Detail))]));
    }

    internal static async Task<Ok<PlanListResponse>> GetPlans(FleetDbContext db, IFleetWriterFactory writers, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return TypedResults.Ok(new PlanListResponse(true, "Nothing is connected yet.", []));

        var plans = await db.ChangePlans.AsNoTracking().Where(x => x.ConnectionId == connection.Id)
            .OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(cancellationToken);
        var counts = await CountsAsync(db, [.. plans.Select(x => x.Id)], cancellationToken);
        var gate = writers.LockFor(connection);

        return TypedResults.Ok(new PlanListResponse(gate.Locked, gate.Reason, [.. plans.Select(x => Summarise(x, counts.GetValueOrDefault(x.Id)))], gate.Limit, gate is { Locked: false, Confirm: true }));
    }

    internal static async Task<Results<Ok<PlanOptionsResponse>, ProblemHttpResult>> GetOptions(
        FleetDbContext db, PlanFactsReader reader, IFleetWriterFactory writers, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return NotConnected();

        var facts = await reader.ReadAsync(connection, cancellationToken);
        var gate = writers.LockFor(connection);
        var reports = facts.Standard.Where(x => x.Kind != Core.Catalog.CatalogKind.SemanticModel).ToList();

        return TypedResults.Ok(new PlanOptionsResponse(
            gate.Locked, gate.Reason,
            facts.NamingRule is not null,
            [.. (facts.NamingRule?.Prefixes ?? []).Select(x => x.Text).Order(StringComparer.OrdinalIgnoreCase)],
            [.. facts.Capacities.Select(x => new PlanCapacityResponse(x.Id, x.Name))],
            [.. ConnectionTemplates.For(facts).Select(x => new ConnectionTemplateResponse(
                x.NamePattern, x.Type, x.GatewayId is null ? null : facts.GatewayName(x.GatewayId), x.CredentialType, x.PathTemplate, x.Customers))],
            [.. facts.UsualAccess.Select(x => $"{x.DisplayName} ({x.Role})")],
            reports.Count,
            reports.Count(facts.Releases.ContainsKey),
            [.. facts.UsualAccess.Select(x => new PlanGrantResponse(x.PrincipalId, x.DisplayName, x.Kind.ToString(), x.Role))],
            gate.Limit,
            gate is { Locked: false, Confirm: true },
            facts.Customers.Count,
            [.. facts.Expected.Packs.Select(pack =>
            {
                var adds = pack.Items.Where(x => x.Kind != Core.Catalog.CatalogKind.SemanticModel && !facts.Standard.Contains(x)).ToList();
                return new PlanPackResponse(pack.Id, pack.Name, adds.Count, adds.Count(facts.Releases.ContainsKey));
            })]));
    }

    private static async Task<Results<Created<PlanResponse>, ValidationProblem, ProblemHttpResult>> CreatePlan(
        CreatePlanRequest request, ClaimsPrincipal user, FleetDbContext db, PlanFactsReader reader, IFleetWriterFactory writers,
        ReleaseReviewService reviews, FleetAlerts alerts, TimeProvider time, ILogger<PlanResponse> logger, CancellationToken cancellationToken)
    {
        var written = await WriteAsync(request, user.FindFirstValue(ClaimTypes.Email) ?? "unknown", db, reader, writers, reviews, alerts, time, logger, cancellationToken);
        if (written.Invalid is { } invalid) return invalid;
        if (written.Problem is { } problem) return problem;
        return TypedResults.Created($"/api/plans/{written.Plan!.Plan.Id}", written.Plan);
    }

    /// <summary>A plan as written, or why it could not be.</summary>
    internal sealed record Written(PlanResponse? Plan, ValidationProblem? Invalid = null, ProblemHttpResult? Problem = null);

    /// <summary>
    /// Writes a plan down, whoever asks: a person on the Changes screen, or a pipeline through the host API.
    /// Nothing is changed.
    /// </summary>
    /// <param name="createdBy">Who the plan is recorded as written by: a person's email address, or "key: name" for an API key.</param>
    internal static async Task<Written> WriteAsync(
        CreatePlanRequest request, string createdBy, FleetDbContext db, PlanFactsReader reader, IFleetWriterFactory writers,
        ReleaseReviewService reviews, FleetAlerts alerts, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
    {
        var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (connection is null) return new Written(null, Problem: NotConnected());

        if (request.Kind is not { } kind)
        {
            return new Written(null, TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Say what the plan is for."] }));
        }

        var facts = await reader.ReadAsync(connection, cancellationToken);
        var result = kind switch
        {
            PlanKind.Onboard => OnboardingPlanner.Plan(facts, new OnboardRequest(
                request.Onboard?.Name, request.Onboard?.CapacityId, request.Onboard?.Prefix,
                (request.Onboard?.Connections ?? []).Where(x => !string.IsNullOrWhiteSpace(x.NamePattern) && !string.IsNullOrWhiteSpace(x.Path))
                    .GroupBy(x => x.NamePattern!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Path!, StringComparer.OrdinalIgnoreCase),
                request.Onboard?.WithConnections ?? true,
                request.Onboard?.Access,
                [.. (request.Onboard?.AddAccess ?? []).Select(x => new NewGrant(x.Principal, x.Kind, x.Role))],
                request.Onboard?.Packs)),
            PlanKind.Offboard => OffboardingPlanner.Plan(facts, request.CustomerId),
            PlanKind.Rollout => RolloutPlanner.Plan(
                facts,
                request.Rollout?.ReleaseId is { } releaseId
                    ? await db.Releases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == releaseId && x.ConnectionId == connection.Id, cancellationToken)
                    : null,
                new RolloutRequest(
                    request.Rollout?.ReleaseId, request.Rollout?.Target, request.Rollout?.FirstWave, request.Rollout?.WaveSize, request.Rollout?.PauseAfterFirstWave,
                    request.CustomerId, request.Rollout?.Environment)),
            PlanKind.Repair => RepairPlanner.Plan(facts, new RepairRequest(request.Repair?.Rules, request.CustomerId)),
            PlanKind.Rebind => RebindPlanner.Plan(facts, new RebindRequest(request.CustomerId, request.Rebind?.IncludePaginated)),
            PlanKind.Rollback => RollbackPlanner.Plan(
                facts,
                request.Rollback?.PlanId is { } rolledOut
                    ? await db.ChangePlans.AsNoTracking().Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == rolledOut && x.ConnectionId == connection.Id, cancellationToken)
                    : null,
                await db.Releases.AsNoTracking().Where(x => x.ConnectionId == connection.Id).ToDictionaryAsync(x => x.Id, cancellationToken),
                new RollbackRequest(request.Rollback?.PlanId, request.Rollback?.FallbackReleaseId, request.Rollback?.RemoveAdded)),
            _ => PlanningResult.Invalid("kind", "That is not a kind of plan."),
        };

        if (result.Draft is not { } draft) return new Written(null, TypedResults.ValidationProblem(result.Errors.ToDictionary(x => x.Key, x => x.Value)));

        // What the checks found goes into the plan, so whoever applies it has read it. Where no connection is
        // known the planner has said so already, customer by customer.
        if (kind == PlanKind.Rollout && request.Rollout?.ReleaseId is { } checkedId
            && await reviews.ReadAsync(connection, checkedId, null, cancellationToken, request.Rollout.Environment) is { } review)
        {
            var found = review.Checks.Where(x => x.Status != CheckStatus.Ok && x.Code != ReleaseChecks.Connection)
                .Select(x => $"Checked before it goes out, {x.Title.ToLowerInvariant()}: {x.Text}").ToList();
            if (found.Count > 0) draft = draft with { Notes = [.. found, .. draft.Notes] };
        }

        var plan = ChangePlan.Create(
            connection.Id, kind, draft, createdBy, time.GetUtcNow(),
            pauseAfterFirstWave: kind == PlanKind.Rollout && request.Rollout?.PauseAfterFirstWave == true);
        db.ChangePlans.Add(plan);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Plan written: {Title}, {Steps} steps. Nothing was changed.", plan.Title, plan.Steps.Count);
        await AskForApprovalAsync(db, alerts, plan, cancellationToken);
        return new Written(await ToResponse(db, plan, connection, writers, cancellationToken));
    }

    internal static async Task<Results<Ok<PlanResponse>, ProblemHttpResult>> GetPlan(
        Guid id, FleetDbContext db, IFleetWriterFactory writers, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.AsNoTracking().Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return NoSuchPlan();
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);
        return TypedResults.Ok(await ToResponse(db, plan, connection, writers, cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeletePlan(Guid id, FleetDbContext db, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return TypedResults.NoContent();
        if (!plan.CanDelete)
        {
            return TypedResults.Problem(
                title: "This plan has been started.", detail: "It is kept as the record of what was done.", statusCode: StatusCodes.Status409Conflict);
        }

        db.ChangePlans.Remove(plan);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static Task<Results<Accepted<PlanResponse>, ProblemHttpResult>> ApplyPlan(
        Guid id, HttpRequest request, FleetDbContext db, IFleetWriterFactory writers, PlanStarter starter, CancellationToken cancellationToken) =>
        StartAsync(id, request, start: true, db, writers, starter, cancellationToken);

    private static Task<Results<Accepted<PlanResponse>, ProblemHttpResult>> ContinuePlan(
        Guid id, HttpRequest request, FleetDbContext db, IFleetWriterFactory writers, PlanStarter starter, CancellationToken cancellationToken) =>
        StartAsync(id, request, start: false, db, writers, starter, cancellationToken);

    private static async Task<Results<Accepted<PlanResponse>, ProblemHttpResult>> StartAsync(
        Guid id, HttpRequest http, bool start, FleetDbContext db, IFleetWriterFactory writers, PlanStarter starter, CancellationToken cancellationToken)
    {
        // The body is optional: most plans need nothing but the word to go.
        ApplyPlanRequest? request = null;
        if (http.HasJsonContentType() && http.ContentLength is not 0)
        {
            try
            {
                request = await http.ReadFromJsonAsync<ApplyPlanRequest>(cancellationToken);
            }
            catch (System.Text.Json.JsonException)
            {
                return TypedResults.Problem(title: "The request body is not valid JSON.", statusCode: StatusCodes.Status400BadRequest);
            }
        }

        var started = await starter.StartAsync(id, request, start, cancellationToken);
        if (!started.Started) return TypedResults.Problem(title: started.Title, detail: started.Detail, statusCode: started.Status);
        return TypedResults.Accepted($"/api/plans/{id}", await ToResponse(db, started.Plan!, started.Connection!, writers, cancellationToken));
    }

    private static async Task<Results<Ok<PlanResponse>, ProblemHttpResult>> CancelPlan(
        Guid id, FleetDbContext db, IFleetWriterFactory writers, TimeProvider time, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return NoSuchPlan();
        if (!plan.CanCancel)
        {
            return TypedResults.Problem(
                title: "This plan cannot be cancelled.", detail: $"It is {plan.Status.ToString().ToLowerInvariant()}.", statusCode: StatusCodes.Status409Conflict);
        }

        // A running plan is stopped by its runner, between two steps, so no step is cut off half-way.
        if (plan.Status == PlanStatus.Running) plan.RequestCancel();
        else plan.Cancel(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);
        return TypedResults.Ok(await ToResponse(db, plan, connection, writers, cancellationToken));
    }

    private readonly record struct StepCounts(int Steps, int Done, int Failed, int Skipped, int Waves);

    private static async Task<Dictionary<Guid, StepCounts>> CountsAsync(FleetDbContext db, List<Guid> planIds, CancellationToken cancellationToken)
    {
        var rows = await db.ChangeSteps.Where(x => planIds.Contains(x.PlanId))
            .GroupBy(x => new { x.PlanId, x.Status })
            .Select(g => new { g.Key.PlanId, g.Key.Status, Count = g.Count(), Waves = g.Max(x => x.Wave) })
            .ToListAsync(cancellationToken);

        return rows.GroupBy(x => x.PlanId).ToDictionary(g => g.Key, g => new StepCounts(
            g.Sum(x => x.Count),
            g.Where(x => x.Status == ChangeStepStatus.Done).Sum(x => x.Count),
            g.Where(x => x.Status == ChangeStepStatus.Failed).Sum(x => x.Count),
            g.Where(x => x.Status == ChangeStepStatus.Skipped).Sum(x => x.Count),
            g.Max(x => x.Waves)));
    }

    private static PlanSummaryResponse Summarise(ChangePlan plan, StepCounts counts) => new(
        plan.Id, plan.Kind, plan.Title, plan.Status, plan.CreatedAt, plan.CreatedBy, plan.StartedAt, plan.FinishedAt, plan.Detail,
        counts.Steps, counts.Done, counts.Failed, counts.Skipped, counts.Waves);

    internal static async Task<PlanResponse> ToResponse(
        FleetDbContext db, ChangePlan plan, Connection connection, IFleetWriterFactory writers, CancellationToken cancellationToken)
    {
        var steps = plan.Steps.OrderBy(x => x.Ordinal).ToList();
        var customers = await db.Customers.AsNoTracking().Where(x => x.ConnectionId == plan.ConnectionId)
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);
        var gate = writers.LockFor(connection);
        var rule = await ApprovalRuleAsync(db, cancellationToken);
        var waiting = Approvals.Waiting(rule, plan);
        var refusal = gate.Locked ? null : await writers.RefusalAsync(
            connection, [.. steps.Where(x => x.Status != ChangeStepStatus.Done).Select(x => x.Operation)], cancellationToken);
        var open = !gate.Locked && refusal is null;
        var counts = new StepCounts(
            steps.Count,
            steps.Count(x => x.Status == ChangeStepStatus.Done),
            steps.Count(x => x.Status == ChangeStepStatus.Failed),
            steps.Count(x => x.Status == ChangeStepStatus.Skipped),
            steps.Count == 0 ? 0 : steps.Max(x => x.Wave));

        return new PlanResponse(
            Summarise(plan, counts),
            plan.Notes,
            steps.Count(x => x.Operation.Destructive),
            gate.Locked,
            gate.Reason,
            open && plan.CanStart && !waiting,
            open && plan.CanContinue,
            plan.CanCancel && !plan.CancelRequested,
            plan.CanDelete,
            [.. steps.Select(x => new PlanStepResponse(
                x.Ordinal, x.Wave,
                x.CustomerId is { } customerId && customers.TryGetValue(customerId, out var name) ? new CustomerRefResponse(customerId, name) : null,
                x.CustomerName, x.Operation.Action, x.Operation.Target, x.Operation.Destructive, x.Summary, x.Status, x.Attempts, x.Error, x.FinishedAt))],
            gate.Limit,
            refusal,
            open ? PlanStarter.ConfirmationOf(plan, gate) : null,
            gate is { Locked: false, Confirm: true },
            // The demo fleet takes no credential. A real gateway does, for every connection still to be made.
            open && gate.Confirm
                ? [.. steps.Where(x => x.Status != ChangeStepStatus.Done).Select(x => x.Operation).OfType<CreateConnection>().Select(x => x.ConnectionName).Distinct(StringComparer.OrdinalIgnoreCase)]
                : [],
            RollbackOf(plan),
            // Approval is asked for on a plan not yet started, and remembered on one that was approved.
            ApprovalOf(rule, plan, waiting));
    }

    private static PlanApprovalResponse? ApprovalOf(ApprovalRule rule, ChangePlan plan, bool waiting)
    {
        var why = plan.Status == PlanStatus.Draft ? Approvals.Why(rule, plan) : null;
        return why is null && plan.ApprovedAt is null
            ? null
            : new PlanApprovalResponse(why ?? "A second person approved it before it was applied.", waiting, plan.ApprovedBy, plan.ApprovedAt);
    }

    /// <summary>Tells the alerts that asked when a plan is written that needs a second person.</summary>
    internal static async Task AskForApprovalAsync(FleetDbContext db, FleetAlerts alerts, ChangePlan plan, CancellationToken cancellationToken)
    {
        if (Approvals.Why(await ApprovalRuleAsync(db, cancellationToken), plan) is { } why)
        {
            await alerts.QueueAsync(AlertMessages.ApprovalWanted(plan.Id, plan.Title, plan.CreatedBy, why), cancellationToken);
        }
    }

    internal static Task<ApprovalRule> ApprovalRuleAsync(FleetDbContext db, CancellationToken cancellationToken) =>
        db.Installations.AsNoTracking().Select(x => x.Approval).SingleOrDefaultAsync(cancellationToken);

    private static async Task<Results<Ok<PlanResponse>, ProblemHttpResult>> ApprovePlan(
        Guid id, ClaimsPrincipal user, FleetDbContext db, IFleetWriterFactory writers, TimeProvider time, ILogger<PlanResponse> logger,
        CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return NoSuchPlan();

        var who = user.FindFirstValue(ClaimTypes.Email) ?? "unknown";
        if (Approvals.WhyNot(await ApprovalRuleAsync(db, cancellationToken), plan, who) is { } whyNot)
        {
            return TypedResults.Problem(title: "This plan cannot be approved by you.", detail: whyNot, statusCode: StatusCodes.Status409Conflict);
        }

        plan.Approve(who, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Plan {PlanId} ({Title}) approved by a second person. Nothing was changed.", plan.Id, plan.Title);
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);
        return TypedResults.Ok(await ToResponse(db, plan, connection, writers, cancellationToken));
    }

    /// <summary>For a rollout: what it published and whether that can be taken back. Null for other kinds of plan.</summary>
    private static PlanRollbackResponse? RollbackOf(ChangePlan plan)
    {
        if (plan.Kind != PlanKind.Rollout || plan.Steps.Select(x => x.Operation).OfType<PublishItem>().FirstOrDefault() is not { } publish) return null;

        var why = RollbackPlanner.Refusal(plan);
        return new PlanRollbackResponse(
            why is null, why, publish.ItemName, publish.Kind, publish.ReleaseId, publish.Version,
            plan.Steps.Count(x => x.Status == ChangeStepStatus.Done && x.Operation is PublishItem));
    }

    private static ProblemHttpResult NotConnected() => TypedResults.Problem(
        title: "Nothing is connected yet.", statusCode: StatusCodes.Status404NotFound);

    private static ProblemHttpResult NoSuchPlan() => TypedResults.Problem(title: "No such plan.", statusCode: StatusCodes.Status404NotFound);
}
