using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PbiOps.Core.Changes;

namespace PbiOps.Data.Changes;

public sealed record PlanEngineOptions
{
    /// <summary>How long a server may hold a plan without renewing. A plan held longer was interrupted and is picked up again.</summary>
    public TimeSpan Lease { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often a step is tried when the service says "not right now".</summary>
    public int MaximumAttempts { get; init; } = 3;

    /// <summary>The longest wait between two tries. A longer wait fails the step instead; the operator continues the plan later.</summary>
    public TimeSpan LongestWait { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Carries a plan out, one step at a time, in order. Every step's state is
/// saved before and after it runs, so a plan interrupted at any point is
/// continued from the step it was on, and that step is safe to run again
/// because every operation is.
/// </summary>
public sealed class PlanExecutor(FleetDbContext db, TimeProvider time, PlanEngineOptions options, ILogger<PlanExecutor> logger)
{
    /// <summary>
    /// Takes the plan for this server. False when it is not running, or another server holds it and
    /// is still renewing its hold.
    /// </summary>
    public async Task<bool> TryClaimAsync(Guid planId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var until = now + options.Lease;
        return await db.ChangePlans
            .Where(x => x.Id == planId && x.Status == PlanStatus.Running && (x.LeaseUntil == null || x.LeaseUntil < now))
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.LeaseUntil, until), cancellationToken) == 1;
    }

    /// <param name="credentials">Credentials for the connections the plan creates, by connection name. Held in memory only.</param>
    public async Task RunAsync(
        Guid planId, IFleetWriter writer, IReadOnlyDictionary<string, ConnectionCredential> credentials, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.Include(x => x.Steps).SingleAsync(x => x.Id == planId, cancellationToken);
        if (plan.Status != PlanStatus.Running) return;

        var steps = plan.Steps.OrderBy(x => x.Ordinal).ToList();
        var created = steps.Where(x => x.Status == ChangeStepStatus.Done && x.ResultId is not null).ToDictionary(x => x.Ordinal, x => x.ResultId!.Value);
        var waves = steps.GroupBy(x => x.Wave).OrderBy(g => g.Key).ToList();

        foreach (var wave in waves)
        {
            // Once a step fails, the rest of that customer's steps in the wave would build on something
            // that is not there. Other customers go on.
            var stopped = new HashSet<string>();

            foreach (var step in wave.Where(x => x.Status is ChangeStepStatus.Pending or ChangeStepStatus.Running))
            {
                if (await db.ChangePlans.Where(x => x.Id == planId).Select(x => x.CancelRequested).SingleAsync(cancellationToken))
                {
                    // The request was written by someone else; read it in before answering it.
                    await db.Entry(plan).ReloadAsync(cancellationToken);
                    plan.Cancel(time.GetUtcNow());
                    await db.SaveChangesAsync(cancellationToken);
                    logger.LogInformation("Plan {PlanId} was cancelled before step {Step}.", planId, step.Ordinal);
                    return;
                }

                var who = step.CustomerId?.ToString() ?? step.CustomerName ?? "";
                if (stopped.Contains(who))
                {
                    step.Skip("An earlier step for the same customer failed.");
                    continue;
                }

                step.Begin(time.GetUtcNow());
                plan.Lease(time.GetUtcNow() + options.Lease);
                await db.SaveChangesAsync(cancellationToken);

                try
                {
                    var operation = step.Operation.Resolve(ordinal => created.TryGetValue(ordinal, out var id)
                        ? id
                        : throw new ChangeFailedException($"Step {ordinal}, which this step builds on, has not produced anything."));
                    var credential = operation is CreateConnection connection ? credentials.GetValueOrDefault(connection.ConnectionName) : null;

                    var outcome = await ApplyAsync(writer, operation, credential, cancellationToken);
                    step.Complete(outcome.CreatedId, time.GetUtcNow());
                    if (outcome.CreatedId is { } createdId) created[step.Ordinal] = createdId;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // The server is stopping. The step stays "running" and is run again when the plan is picked up.
                    throw;
                }
                catch (Exception exception)
                {
                    step.Fail(Describe(exception), time.GetUtcNow());
                    stopped.Add(who);
                    logger.LogWarning(exception, "Plan {PlanId}: step {Step} failed.", planId, step.Ordinal);
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            var failed = wave.Count(x => x.Status == ChangeStepStatus.Failed);
            if (failed > 0)
            {
                var skipped = wave.Count(x => x.Status == ChangeStepStatus.Skipped);
                plan.Fail(
                    (waves.Count > 1 ? $"Wave {wave.Key}: " : "")
                    + $"{(failed == 1 ? "1 step" : $"{failed:N0} steps")} failed"
                    + (skipped > 0 ? $" and {(skipped == 1 ? "1 was" : $"{skipped:N0} were")} skipped" : "")
                    + ". Nothing after it was started. Continue to try again from there.",
                    time.GetUtcNow());
                await db.SaveChangesAsync(cancellationToken);
                return;
            }

            if (plan.PauseAfterFirstWave && wave.Key == waves[0].Key && waves.Count > 1)
            {
                plan.Pause("The first wave is done. Check it, then continue with the rest.");
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        plan.Succeed(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<OperationOutcome> ApplyAsync(
        IFleetWriter writer, FleetOperation operation, ConnectionCredential? credential, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await writer.ApplyAsync(operation, credential, cancellationToken);
            }
            catch (TransientChangeException busy) when (attempt < options.MaximumAttempts && (busy.RetryAfter ?? TimeSpan.Zero) <= options.LongestWait)
            {
                await Task.Delay(busy.RetryAfter ?? TimeSpan.FromSeconds(2 * attempt), time, cancellationToken);
            }
        }
    }

    private static string Describe(Exception exception) => exception switch
    {
        ChangeFailedException => exception.Message,
        TransientChangeException { RetryAfter: { } wait } => $"{exception.Message} Try again in {Math.Ceiling(wait.TotalMinutes):N0} minutes.",
        TransientChangeException => $"{exception.Message} It was tried more than once.",
        // What an unexpected error says is for the log, not for the screen.
        _ => "An unexpected error stopped this step. The server log has the details.",
    };
}
