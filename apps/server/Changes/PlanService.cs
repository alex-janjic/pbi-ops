using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Data;
using PbiOps.Data.Changes;

namespace PbiOps.Server.Changes;

/// <summary>
/// Runs plans in the background, one at a time. A plan is started by putting
/// it in the queue; a plan that a restart interrupted is found again by its
/// expired hold and carried on from the step it was on.
/// </summary>
internal sealed class PlanService(
    IServiceScopeFactory scopes, IFleetWriterFactory writers, SyncService imports, TimeProvider time, ILogger<PlanService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly IReadOnlyDictionary<string, ConnectionCredential> NoCredentials = new Dictionary<string, ConnectionCredential>();

    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>();

    // Credentials for connections a plan creates. They exist here, in memory, while the plan runs, and nowhere else.
    private readonly ConcurrentDictionary<Guid, IReadOnlyDictionary<string, ConnectionCredential>> _credentials = new();

    public void Enqueue(Guid planId, IReadOnlyDictionary<string, ConnectionCredential>? credentials = null)
    {
        if (credentials is { Count: > 0 }) _credentials[planId] = credentials;
        _queue.Writer.TryWrite(planId);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var due = new List<Guid>();

            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(PollInterval);
                try
                {
                    due.Add(await _queue.Reader.ReadAsync(wait.Token));
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // Nothing was queued in this interval. Look for interrupted plans.
                }

                while (_queue.Reader.TryRead(out var more)) due.Add(more);
                due.AddRange(await InterruptedAsync(stoppingToken));

                foreach (var planId in due.Distinct()) await RunAsync(planId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The plan runner hit an error and carries on.");
            }
        }
    }

    private async Task<List<Guid>> InterruptedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var now = time.GetUtcNow();
        return await db.ChangePlans.Where(x => x.Status == PlanStatus.Running && (x.LeaseUntil == null || x.LeaseUntil < now))
            .Select(x => x.Id).ToListAsync(cancellationToken);
    }

    private async Task RunAsync(Guid planId, CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var connection = await db.Connections.AsNoTracking()
            .SingleAsync(c => db.ChangePlans.Any(p => p.Id == planId && p.ConnectionId == c.Id), stoppingToken);
        // The plan works in its own tenant.
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(connection.Id);

        var executor = scope.ServiceProvider.GetRequiredService<PlanExecutor>();
        if (!await executor.TryClaimAsync(planId, stoppingToken)) return;

        try
        {
            using var writer = await writers.TryCreateAsync(connection, stoppingToken);
            if (writer is null)
            {
                // The API never starts a plan on a locked connection. A plan that is running on one anyway is stopped here.
                await FailAsync(planId, writers.LockFor(connection).Reason ?? "Applying changes is locked for this connection.");
                return;
            }

            // Asked again here, where the plan actually runs: it may have been started before the limits changed.
            var left = await db.ChangeSteps.AsNoTracking().Where(x => x.PlanId == planId && x.Status != ChangeStepStatus.Done)
                .OrderBy(x => x.Ordinal).ToListAsync(stoppingToken);
            if (await writers.RefusalAsync(connection, [.. left.Select(x => x.Operation)], stoppingToken) is { } refusal)
            {
                await FailAsync(planId, refusal);
                return;
            }

            await executor.RunAsync(planId, writer, _credentials.GetValueOrDefault(planId) ?? NoCredentials, stoppingToken);
            logger.LogInformation("Plan {PlanId} ran to a stop.", planId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Plan {PlanId} stopped on an unexpected error.", planId);
            await FailAsync(planId, "The plan stopped on an unexpected error. The server log has the details. Continue to try again.");
        }

        await FinishAsync(planId, connection, stoppingToken);
    }

    private async Task FailAsync(Guid planId, string why)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var plan = await db.ChangePlans.SingleOrDefaultAsync(x => x.Id == planId && x.Status == PlanStatus.Running, CancellationToken.None);
        if (plan is null) return;
        plan.Fail(why, time.GetUtcNow());
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task FinishAsync(Guid planId, Connection connection, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(connection.Id);
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var status = await db.ChangePlans.Where(x => x.Id == planId).Select(x => x.Status).SingleAsync(cancellationToken);

        // A plan that is paused or failed may be continued, and then needs its credentials again.
        if (status is PlanStatus.Succeeded or PlanStatus.Cancelled) _credentials.TryRemove(planId, out _);
        if (status == PlanStatus.Running) return;

        try
        {
            await scope.ServiceProvider.GetRequiredService<FleetEvents>().PlanFinishedAsync(planId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Plan {PlanId} stopped, but saying so to the webhooks failed.", planId);
        }

        // What the plan changed is only on screen after the estate is read again, so read it again.
        if (await db.ChangeSteps.AnyAsync(x => x.PlanId == planId && x.Status == ChangeStepStatus.Done, cancellationToken))
        {
            await imports.TryStartAsync(connection.Id, cancellationToken, againIfBusy: true);
        }
    }
}
