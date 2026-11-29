using Microsoft.EntityFrameworkCore;
using Npgsql;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Data;
using PbiOps.Server.Api;

namespace PbiOps.Server.Changes;

/// <summary>
/// How a request to start or continue a plan ended: the plan, now on its way, or why it was refused.
/// A refusal carries the HTTP status that says what kind of no it is.
/// </summary>
internal sealed record PlanStart(ChangePlan? Plan, Connection? Connection, int Status, string? Title = null, string? Detail = null)
{
    public bool Started => Title is null;

    public static PlanStart Refused(int status, string title, string? detail = null) => new(null, null, status, title, detail);
}

/// <summary>
/// The one way a plan is started or continued, whoever asks: a person on the Changes screen, or a
/// pipeline through the host API. Every rule about whether a plan may go is checked here, so a new
/// rule holds for every way in.
/// </summary>
internal sealed class PlanStarter(FleetDbContext db, IFleetWriterFactory writers, PlanService runner, TimeProvider time, ILogger<PlanStarter> logger)
{
    /// <param name="start">True to start a plan that is a draft; false to continue one that is paused or failed.</param>
    public async Task<PlanStart> StartAsync(Guid id, ApplyPlanRequest? request, bool start, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (plan is null) return PlanStart.Refused(StatusCodes.Status404NotFound, "No such plan.");
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == plan.ConnectionId, cancellationToken);

        // The lock is checked before anything else: on a read-only connection no plan ever leaves Draft.
        var gate = writers.LockFor(connection);
        if (gate.Locked)
        {
            logger.LogWarning("Refused to apply plan {PlanId}: the connection is read-only.", id);
            return PlanStart.Refused(StatusCodes.Status423Locked, "Applying changes is locked.", gate.Reason);
        }

        // Open, but not for everything: a plan that reaches outside what may be changed stays where it is.
        var left = plan.Steps.Where(x => x.Status != ChangeStepStatus.Done).OrderBy(x => x.Ordinal).Select(x => x.Operation).ToList();
        if (await writers.RefusalAsync(connection, left, cancellationToken) is { } refusal)
        {
            logger.LogWarning("Refused to apply plan {PlanId}: {Refusal}", id, refusal);
            return PlanStart.Refused(StatusCodes.Status423Locked, "This plan stays locked.", refusal);
        }

        if (start ? !plan.CanStart : !plan.CanContinue)
        {
            return PlanStart.Refused(
                StatusCodes.Status409Conflict,
                start ? "This plan cannot be started." : "This plan cannot be continued.",
                $"It is {plan.Status.ToString().ToLowerInvariant()}{(plan.Steps.Count == 0 ? " and has no steps" : "")}.");
        }

        // A plan that needs a second person waits for one, however it is asked to start: from the screen or a pipeline.
        if (start && Approvals.Why(await PlanEndpoints.ApprovalRuleAsync(db, cancellationToken), plan) is { } why && plan.ApprovedAt is null)
        {
            logger.LogWarning("Refused to apply plan {PlanId}: it waits for a second person.", id);
            return PlanStart.Refused(
                StatusCodes.Status409Conflict,
                "This plan waits for a second person.",
                $"{why} {plan.CreatedBy} wrote it; someone else on the team approves it on the plan's page.");
        }

        // In a real estate the word to go is not enough: the workspace is named by whoever applies the plan.
        if (ConfirmationOf(plan, gate) is { } text && !string.Equals(request?.Confirm?.Trim(), text, StringComparison.Ordinal))
        {
            return PlanStart.Refused(
                StatusCodes.Status400BadRequest,
                "Type what this plan changes to go on.",
                $"This plan changes Power BI. Send {{ \"confirm\": \"{text}\" }} to apply it.");
        }

        if (start)
        {
            plan.Start(time.GetUtcNow());

            // An onboarding that gives packs says so now, when it is applied: a plan that is only written gives nobody anything.
            if (plan.GivesTo is { } customerKey && plan.GivesPacks.Count > 0)
            {
                var packs = await db.Packs.Where(x => plan.GivesPacks.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken);
                var given = await db.PackAssignments.Where(x => x.CustomerKey == customerKey && packs.Contains(x.PackId)).Select(x => x.PackId).ToListAsync(cancellationToken);
                db.PackAssignments.AddRange(packs.Except(given).Select(packId => Core.Catalog.PackAssignment.Create(packId, customerKey, time.GetUtcNow())));
            }
        }
        else
        {
            plan.Continue();
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return PlanStart.Refused(
                StatusCodes.Status409Conflict, "Another plan is running.", "Plans run one at a time. Wait for it to stop, or cancel it.");
        }

        var credentials = (request?.Credentials ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x.ConnectionName) && x.Username is not null && x.Password is not null)
            .GroupBy(x => x.ConnectionName!).ToDictionary(g => g.Key, g => new ConnectionCredential(g.Last().Username!, g.Last().Password!));
        runner.Enqueue(plan.Id, credentials);

        logger.LogInformation("Plan {PlanId} ({Title}) {Verb}.", plan.Id, plan.Title, start ? "started" : "continued");
        return new PlanStart(plan, connection, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// What must be typed to apply the plan in a real estate: the workspace it changes, or how many when there are several.
    /// Nothing is asked for in the demo fleet.
    /// </summary>
    public static string? ConfirmationOf(ChangePlan plan, ChangeLock gate)
    {
        if (gate is not { Locked: false, Confirm: true }) return null;
        var workspaces = plan.Steps.OrderBy(x => x.Ordinal).Select(x => x.Operation.InWorkspace).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return workspaces.Count switch { 0 => plan.Title, 1 => workspaces[0], _ => $"{workspaces.Count} workspaces" };
    }
}
