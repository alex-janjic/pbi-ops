using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Data;
using PbiOps.Data.Sync;

namespace PbiOps.Server;

/// <summary>
/// Runs imports in the background, one at a time, so a request that starts
/// one returns at once. An import interrupted by a restart is marked failed
/// when the server comes back; it never stays "running" forever.
/// </summary>
internal sealed class SyncService(IServiceScopeFactory scopes, TimeProvider time, ILogger<SyncService> logger) : BackgroundService
{
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>();

    public void Enqueue(Guid runId) => _queue.Writer.TryWrite(runId);

    // Set when an import was asked for while one was running: what that one read may already be out of date.
    private Guid? _importAgainFor;
    private readonly Lock _againLock = new();

    /// <summary>Starts an import unless one is running already. Returns the new run's ID, or null when one was running.</summary>
    /// <param name="againIfBusy">True to import once more after the running import, so nothing changed meanwhile is missed.</param>
    public async Task<Guid?> TryStartAsync(Guid connectionId, CancellationToken cancellationToken, bool againIfBusy = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var run = SyncRun.Start(connectionId, time.GetUtcNow());
        db.SyncRuns.Add(run);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            if (againIfBusy)
            {
                lock (_againLock) _importAgainFor = connectionId;
            }

            return null;
        }

        Enqueue(run.Id);
        return run.Id;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        foreach (var run in await db.SyncRuns.Where(x => x.Status == SyncStatus.Running).ToListAsync(cancellationToken))
        {
            run.Fail("The server stopped while this import was running. Nothing was removed. Start it again.", time.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var runId in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
                var connection = await db.Connections.AsNoTracking()
                    .SingleAsync(c => db.SyncRuns.Any(r => r.Id == runId && r.ConnectionId == c.Id), stoppingToken);
                // The import works in its own tenant: what it reads and writes, and what it says, are that tenant's.
                scope.ServiceProvider.GetRequiredService<TenantContext>().Use(connection.Id);

                var readers = scope.ServiceProvider.GetRequiredService<IFleetReaderFactory>();
                await scope.ServiceProvider.GetRequiredService<EstateImporter>()
                    .RunAsync(runId, workspaceIds => readers.Create(connection, workspaceIds), stoppingToken);
                logger.LogInformation("Import {RunId} finished.", runId);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // The importer has already marked the run failed with a sentence for the operator.
                logger.LogError(exception, "Import {RunId} failed.", runId);
            }

            Guid? again;
            lock (_againLock)
            {
                again = _importAgainFor;
                _importAgainFor = null;
            }

            if (again is { } connectionId) await TryStartAsync(connectionId, stoppingToken);
        }
    }
}
