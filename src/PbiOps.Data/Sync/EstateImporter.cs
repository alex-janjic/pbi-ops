using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PbiOps.Core.Connections;
using PbiOps.Core.Estate;
using PbiOps.Core.Fleet;
using PbiOps.Core.Usage;

namespace PbiOps.Data.Sync;

/// <summary>
/// Reads the capacities in scope through a fleet reader and writes what it
/// finds to the database. It only ever reads from the source.
/// </summary>
public sealed class EstateImporter(
    FleetDbContext db, CustomerAssigner customers, FindingsReader findings, FleetEvents events, FreshnessReader freshness, TimeProvider time, ILogger<EstateImporter> logger)
{
    /// <summary>Workspaces written per database round trip.</summary>
    private const int BatchSize = 25;

    /// <summary>
    /// Runs one import to its end. The run row must already exist and be Running.
    ///
    /// The inventory comes first and must succeed: if it fails, the run fails and nothing is marked
    /// removed. The steps after it (lineage, connections, refresh) each stand on their own: one that
    /// fails is recorded as failed, changes nothing it had stored before, and does not undo the rest.
    /// </summary>
    /// <param name="readers">Builds a reader that may ask about the given imported workspaces by ID.</param>
    public async Task RunAsync(Guid runId, Func<IReadOnlyCollection<Guid>, IFleetReader> readers, CancellationToken cancellationToken)
    {
        var run = await db.SyncRuns.SingleAsync(x => x.Id == runId, cancellationToken);
        var connection = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == run.ConnectionId, cancellationToken);
        var capacityIds = connection.Scope.Select(x => x.CapacityId).ToList();
        var customersBefore = await events.CustomersAsync(connection.Id, cancellationToken);
        int removed;

        // Who has access, per workspace, as far as a source said it during this run, and which source had the last
        // word. A workspace no source spoke of keeps what was stored for it.
        var accessRead = new Dictionary<Guid, AccessRead>();

        try
        {
            using var reader = readers([]);
            var batch = new List<WorkspaceInfo>(BatchSize);
            await foreach (var workspace in reader.GetWorkspacesAsync(capacityIds, cancellationToken))
            {
                batch.Add(workspace);
                if (batch.Count < BatchSize) continue;
                await WriteAsync(connection, run, batch, accessRead, cancellationToken);
                batch.Clear();
            }

            if (batch.Count > 0) await WriteAsync(connection, run, batch, accessRead, cancellationToken);

            // Every capacity in scope was read to its end, so anything this run did not see is gone.
            removed = await MarkRemovedAsync(connection.Id, run.Id, capacityIds, cancellationToken);
            run.Record(new SyncStep(SyncSteps.Inventory, StepStatus.Succeeded, run.Workspaces, null));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var failed = await db.SyncRuns.SingleAsync(x => x.Id == runId, CancellationToken.None);
            failed.Record(new SyncStep(SyncSteps.Inventory, StepStatus.Failed, 0, Describe(exception)));
            failed.Fail(Describe(exception), time.GetUtcNow());
            await db.SaveChangesAsync(CancellationToken.None);
            try
            {
                await events.ImportFailedAsync(Describe(exception), CancellationToken.None);
            }
            catch (Exception alerting)
            {
                logger.LogError(alerting, "Import {RunId} failed, and saying so to the alerts failed too.", runId);
            }

            throw;
        }

        // The workspaces just imported are now in scope, so the reader may ask about them by ID.
        var workspaceIds = await db.Workspaces
            .Where(x => x.ConnectionId == connection.Id && x.RemovedAt == null && capacityIds.Contains(x.CapacityId))
            .Select(x => x.Id).ToListAsync(cancellationToken);

        using (var reader = readers(workspaceIds))
        {
            var lineage = await StepAsync(run, SyncSteps.Lineage, () => ImportScanAsync(reader, workspaceIds, accessRead, cancellationToken), cancellationToken);

            // Access can come with the workspace list, from the scan, or both. Said by neither, for any workspace, it was not
            // read at all: that is a gap to show, never a fleet nobody has access to.
            var said = accessRead.Where(x => workspaceIds.Contains(x.Key)).Select(x => x.Value).ToList();
            run.Record(workspaceIds.Count == 0 || said.Count > 0
                ? new SyncStep(SyncSteps.Access, StepStatus.Succeeded, said.Sum(x => x.Grants), AccessSource(said, workspaceIds.Count))
                : new SyncStep(SyncSteps.Access, StepStatus.Failed, 0,
                    "Microsoft said who has access for no workspace, neither with the workspace list nor in the metadata scan. What was stored before is kept."));
            await db.SaveChangesAsync(cancellationToken);

            if (lineage is null)
            {
                // Which gateways matter is learned from lineage. Without it, storing connections would mean
                // storing every connection in the tenant, so this step is left out rather than widened.
                run.Record(new SyncStep(SyncSteps.Connections, StepStatus.Skipped, 0, "Needs the lineage step, which shows which gateways your models use."));
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                await StepAsync(run, SyncSteps.Connections, () => ImportConnectionsAsync(connection, run.Id, reader, cancellationToken), cancellationToken);
            }

            await StepAsync(run, SyncSteps.Refresh, () => ImportRefreshAsync(reader, capacityIds, workspaceIds, cancellationToken), cancellationToken);

            // An owner can switch the activity log off. The step is then left out, not recorded as skipped: nothing is missing.
            if (connection.ReadsUsage) await ImportUsageAsync(run, connection.Id, reader, workspaceIds, cancellationToken);

            await ImportSubscriptionsAsync(run, connection.Id, reader, workspaceIds, cancellationToken);
        }

        // New workspaces get their customer from the rule the operator confirmed. Without a rule nothing is guessed.
        if (connection.NamingRule is { } rule)
        {
            db.ChangeTracker.Clear();
            db.Attach(run);
            await customers.ApplyAsync(connection.Id, rule, cancellationToken);
        }

        // The customers as this import leaves them, to tell what it found from what someone else changed meanwhile.
        var customersAfter = await events.CustomersAsync(connection.Id, cancellationToken);

        // Note how old each customer's data is now, for the record of whether the promise was kept, before the import says
        // it is done. Only an import that read refresh state can say; noting it must not make the import look failed.
        if (run.Steps.Any(x => x.Name == SyncSteps.Refresh && x.Status == StepStatus.Succeeded))
        {
            try
            {
                await freshness.RecordAsync(run.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Import {RunId} read everything, but noting how fresh each customer's data is failed.", run.Id);
                // What was half-noted is dropped, so finishing the import does not try it again.
                db.ChangeTracker.Clear();
                db.Attach(run);
            }
        }

        run.Succeed(removed, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);

        // A dismissed finding that this import shows to be gone is forgotten, so it is shown again if it returns.
        await findings.PruneDismissalsAsync(cancellationToken);

        // Say what this import found. A failure to say it must not make a finished import look failed.
        try
        {
            await events.ImportFinishedAsync(run, customersBefore, customersAfter, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Import {RunId} finished, but saying so to the webhooks failed.", run.Id);
        }
    }

    /// <summary>Runs one later step. A failure is recorded on the run and does not stop the import.</summary>
    private async Task<int?> StepAsync(SyncRun run, string name, Func<Task<int>> step, CancellationToken cancellationToken)
    {
        try
        {
            var count = await step();
            db.ChangeTracker.Clear();
            db.Attach(run);
            run.Record(new SyncStep(name, StepStatus.Succeeded, count, null));
            await db.SaveChangesAsync(cancellationToken);
            return count;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever the step had half-written is dropped; what an earlier import stored stays as it was.
            db.ChangeTracker.Clear();
            db.Attach(run);
            run.Record(new SyncStep(name, StepStatus.Failed, 0, Describe(exception)));
            await db.SaveChangesAsync(CancellationToken.None);
            return null;
        }
    }

    private async Task<int> ImportScanAsync(IFleetReader reader, List<Guid> workspaceIds, Dictionary<Guid, AccessRead> accessRead, CancellationToken cancellationToken)
    {
        var scan = await reader.ScanAsync(workspaceIds, cancellationToken);
        var lineage = scan.Datasources;
        var models = await db.SemanticModels.Where(x => workspaceIds.Contains(x.WorkspaceId)).Select(x => x.Id).ToListAsync(cancellationToken);
        var known = models.ToHashSet();

        // Lineage is the current truth for these models: replace it in one transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.ModelDatasources.Where(x => models.Contains(x.SemanticModelId)).ExecuteDeleteAsync(cancellationToken);
        var rows = lineage.Where(x => known.Contains(x.SemanticModelId))
            .DistinctBy(x => (x.SemanticModelId, x.DatasourceId)).Select(ModelDatasource.Create).ToList();
        db.ModelDatasources.AddRange(rows);

        // The scan is the source Microsoft keeps for who has access. Where it speaks of a workspace, its word replaces
        // whatever the workspace list said.
        var spoken = scan.Access.Where(x => workspaceIds.Contains(x.Key)).ToList();
        var ids = spoken.Select(x => x.Key).ToList();
        var stored = (await db.WorkspaceAccess.Where(x => ids.Contains(x.WorkspaceId)).ToListAsync(cancellationToken))
            .ToDictionary(x => (x.WorkspaceId, x.PrincipalId));
        foreach (var (workspaceId, listed) in spoken) accessRead[workspaceId] = new AccessRead(WriteAccess(workspaceId, listed, stored), FromScan: true);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return rows.Count;
    }

    private async Task<int> ImportConnectionsAsync(Connection connection, Guid runId, IFleetReader reader, CancellationToken cancellationToken)
    {
        var connectionId = connection.Id;
        var gateways = await reader.GetGatewaysAsync(cancellationToken);
        var connections = await reader.GetConnectionsAsync(cancellationToken);

        // The source lists every gateway and connection in the tenant. Only gateways that in-scope models
        // actually use are kept with the connections on them, and the ones the owner put in scope by hand
        // with the connections that are named after a workspace in scope. The rest is dropped here and never stored.
        var used = await db.ModelDatasources
            .Where(x => x.GatewayId != null && db.SemanticModels.Any(m => m.Id == x.SemanticModelId
                && db.Workspaces.Any(w => w.Id == m.WorkspaceId && w.ConnectionId == connectionId)))
            .Select(x => x.GatewayId!.Value).Distinct().ToListAsync(cancellationToken);
        var keep = used.ToHashSet();
        keep.UnionWith(connection.Gateways.Select(x => x.GatewayId));

        // A gateway chosen by hand may be shared with estates that are none of this installation's business.
        // Of what sits on it, only a connection named the way PBI-Ops names one, after a workspace in scope, is this fleet's.
        var workspaceNames = await db.Workspaces.Where(x => x.ConnectionId == connectionId && x.RemovedAt == null).Select(x => x.Name).ToListAsync(cancellationToken);
        bool Ours(DataConnectionInfo item) => item.GatewayId is { } gatewayId
            && (used.Contains(gatewayId) || (keep.Contains(gatewayId) && workspaceNames.Any(name => item.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))));

        var existingGateways = await db.Gateways.Where(x => x.ConnectionId == connectionId).ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var gateway in gateways.Where(x => keep.Contains(x.Id)).DistinctBy(x => x.Id))
        {
            if (existingGateways.TryGetValue(gateway.Id, out var existing)) existing.Seen(gateway, runId);
            else db.Gateways.Add(Gateway.Create(connectionId, gateway, runId));
        }

        var existingConnections = await db.DataConnections.Where(x => x.ConnectionId == connectionId).ToDictionaryAsync(x => x.Id, cancellationToken);
        var kept = connections.Where(Ours).DistinctBy(x => x.Id).ToList();
        foreach (var item in kept)
        {
            if (existingConnections.TryGetValue(item.Id, out var existing)) existing.Seen(item, runId);
            else db.DataConnections.Add(DataConnection.Create(connectionId, item, runId));
        }

        await db.SaveChangesAsync(cancellationToken);

        var now = time.GetUtcNow();
        await db.Gateways.Where(x => x.ConnectionId == connectionId && x.RemovedAt == null && x.LastSeenRunId != runId)
            .ExecuteUpdateAsync(x => x.SetProperty(g => g.RemovedAt, now), cancellationToken);
        await db.DataConnections.Where(x => x.ConnectionId == connectionId && x.RemovedAt == null && x.LastSeenRunId != runId)
            .ExecuteUpdateAsync(x => x.SetProperty(c => c.RemovedAt, now), cancellationToken);
        return kept.Count;
    }

    private async Task<int> ImportRefreshAsync(IFleetReader reader, List<Guid> capacityIds, List<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var states = (await reader.GetRefreshStatesAsync(capacityIds, cancellationToken))
            .DistinctBy(x => x.SemanticModelId).ToDictionary(x => x.SemanticModelId);
        var models = await db.SemanticModels.Where(x => workspaceIds.Contains(x.WorkspaceId) && x.RemovedAt == null).ToListAsync(cancellationToken);

        // A model the source does not list has no refresh on record: that is recorded as "none", not left stale.
        var matched = 0;
        foreach (var model in models)
        {
            var found = states.TryGetValue(model.Id, out var state);
            model.RecordRefresh(found ? state : null);
            if (found) matched++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return matched;
    }

    /// <summary>
    /// Reads the days of Power BI's activity log that can be read and have not been, oldest first, and stores how often
    /// each report was opened on each. Every day is saved on its own, so a day read is never read again, and an import
    /// that stops part-way keeps what it read. Only counts are stored.
    /// </summary>
    private async Task ImportUsageAsync(SyncRun run, Guid connectionId, IFleetReader reader, List<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        // With nothing in scope there is nothing to count, and the days stay unread for when there is.
        if (workspaceIds.Count == 0)
        {
            run.Record(new SyncStep(SyncSteps.Usage, StepStatus.Succeeded, 0, null));
            await db.SaveChangesAsync(CancellationToken.None);
            return;
        }

        var now = time.GetUtcNow();
        var read = (await db.UsageDays.Where(x => x.ConnectionId == connectionId).Select(x => x.Day).ToListAsync(cancellationToken)).ToHashSet();
        var days = UsagePeriod.ToRead(now, read);
        var done = 0;

        try
        {
            foreach (var day in days)
            {
                var views = await reader.GetReportViewsAsync(day, workspaceIds, cancellationToken);

                // Only reports that were imported are counted; a view of one PBI-Ops does not know is dropped.
                var ids = views.Select(x => x.ReportId).Distinct().ToList();
                var known = (await db.Reports.Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, x.WorkspaceId }).ToListAsync(cancellationToken))
                    .ToDictionary(x => x.Id, x => x.WorkspaceId);
                var stored = await db.ReportUsage.Where(x => x.Day == day && ids.Contains(x.ReportId)).ToDictionaryAsync(x => x.ReportId, cancellationToken);

                var total = 0;
                foreach (var item in views.GroupBy(x => x.ReportId))
                {
                    if (!known.TryGetValue(item.Key, out var workspaceId)) continue;
                    var row = stored.GetValueOrDefault(item.Key);
                    if (row is null) db.ReportUsage.Add(row = ReportUsage.Create(item.Key, workspaceId, day));
                    row.RecordViews(item.Sum(x => x.Views), item.Sum(x => x.Viewers));
                    total += row.Views;
                }

                db.UsageDays.Add(UsageDay.Create(connectionId, day, time.GetUtcNow(), total));
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
                db.Attach(run);
                done++;
            }

            run.Record(new SyncStep(SyncSteps.Usage, StepStatus.Succeeded, done, null));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            db.Attach(run);
            logger.LogWarning(exception, "Reading the activity log stopped after {Done} of {Days} days.", done, days.Count);

            // Running out of the hourly budget part-way is how a first read of four weeks can end. What was read is kept,
            // and the next import goes on where this one stopped, so that is not a failure.
            var left = days.Count - done;
            run.Record(done > 0 && exception.GetType().Name == "RateBudgetExceededException"
                ? new SyncStep(SyncSteps.Usage, StepStatus.Succeeded, done,
                    $"{Days(done)} of the activity log {Were(done)} read. The hourly request budget ran out, so the next import reads the other {Days(left)}.")
                : new SyncStep(SyncSteps.Usage, StepStatus.Failed, done, done == 0
                    ? Describe(exception).Replace(" Nothing was removed.", "", StringComparison.Ordinal)
                    : $"{Days(done)} of the activity log {Were(done)} read and kept; {Days(left)} {Were(left)} not. {Describe(exception).Replace(" Nothing was removed.", "", StringComparison.Ordinal)}"));
        }

        await db.SaveChangesAsync(CancellationToken.None);

        static string Days(int count) => count == 1 ? "1 day" : $"{count} days";
        static string Were(int count) => count == 1 ? "was" : "were";
    }

    /// <summary>
    /// Reads the Power BI subscriptions of the people who have access to a workspace in scope, and of anyone already known
    /// to own one, so an owner who lost access is still read. Power BI lists subscriptions only per person, at a request
    /// each, so the people read least recently go first and each person is saved on their own: an import that runs out of
    /// its hourly budget keeps what it read, and the next one goes on with the others. Only subscriptions on imported
    /// reports are kept; the rest of what a person has subscribed to is dropped as it is read.
    /// </summary>
    private async Task ImportSubscriptionsAsync(SyncRun run, Guid connectionId, IFleetReader reader, List<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var done = 0;
        var total = 0;
        try
        {
            // A subscription on a report that is gone, or no longer in scope, has nothing left to send.
            await db.Subscriptions
                .Where(x => x.ConnectionId == connectionId
                    && !db.Reports.Any(r => r.Id == x.ReportId && r.RemovedAt == null && workspaceIds.Contains(r.WorkspaceId)))
                .ExecuteDeleteAsync(cancellationToken);

            // People listed with access, by their ID in Microsoft Entra. Groups and apps own no subscriptions.
            var listed = await db.WorkspaceAccess.AsNoTracking()
                .Where(x => x.Kind == PrincipalKind.User && x.GraphId != null && workspaceIds.Contains(x.WorkspaceId))
                .Select(x => new { Id = x.GraphId!.Value, x.DisplayName }).ToListAsync(cancellationToken);
            var names = listed.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().DisplayName);
            var owning = (await db.Subscriptions.Where(x => x.ConnectionId == connectionId).Select(x => x.OwnerId).Distinct().ToListAsync(cancellationToken)).ToHashSet();

            var owners = await db.SubscriptionOwners.Where(x => x.ConnectionId == connectionId).ToDictionaryAsync(x => x.PersonId, cancellationToken);
            foreach (var (id, name) in names)
            {
                if (owners.TryGetValue(id, out var known)) known.Named(name);
                else db.SubscriptionOwners.Add(owners[id] = SubscriptionOwner.Create(connectionId, id, name));
            }

            // Someone who has neither access nor a subscription here is of no more interest.
            foreach (var gone in owners.Values.Where(x => !names.ContainsKey(x.PersonId) && !owning.Contains(x.PersonId)).ToList())
            {
                db.SubscriptionOwners.Remove(gone);
                owners.Remove(gone.PersonId);
            }

            await db.SaveChangesAsync(cancellationToken);
            var queue = owners.Values.OrderBy(x => x.ReadAt ?? DateTimeOffset.MinValue).ThenBy(x => x.PersonId).Select(x => x.PersonId).ToList();
            total = queue.Count;
            db.ChangeTracker.Clear();
            db.Attach(run);

            var reports = await db.Reports.AsNoTracking().Where(x => x.RemovedAt == null && workspaceIds.Contains(x.WorkspaceId))
                .Select(x => new { x.Id, x.WorkspaceId }).ToDictionaryAsync(x => x.Id, x => x.WorkspaceId, cancellationToken);

            foreach (var personId in queue)
            {
                var read = await reader.GetSubscriptionsAsync(personId, cancellationToken);
                var now = time.GetUtcNow();

                // Power BI says whose they are only by being asked for that person.
                var kept = read.Where(x => reports.ContainsKey(x.ArtifactId)).DistinctBy(x => x.Id).Select(x => x with { OwnerId = personId }).ToList();
                var ids = kept.Select(x => x.Id).ToList();
                var stored = await db.Subscriptions
                    .Where(x => x.ConnectionId == connectionId && (x.OwnerId == personId || ids.Contains(x.Id)))
                    .ToDictionaryAsync(x => x.Id, cancellationToken);

                foreach (var item in kept)
                {
                    if (stored.Remove(item.Id, out var existing)) existing.Seen(reports[item.ArtifactId], item, now);
                    else db.Subscriptions.Add(Subscription.Create(connectionId, reports[item.ArtifactId], item, now));
                }

                // What this person no longer has is gone: their list was read to its end.
                db.Subscriptions.RemoveRange(stored.Values.Where(x => x.OwnerId == personId));

                var owner = await db.SubscriptionOwners.SingleAsync(x => x.ConnectionId == connectionId && x.PersonId == personId, cancellationToken);
                owner.Read(now);
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
                db.Attach(run);
                done++;
            }

            run.Record(new SyncStep(SyncSteps.Subscriptions, StepStatus.Succeeded, await CountSubscriptionsAsync(), null));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            db.Attach(run);
            logger.LogWarning(exception, "Reading subscriptions stopped after {Done} of {Total} people.", done, total);

            // A fleet with many people takes more than one hour's budget. What was read is kept, and the next import
            // starts with the people this one did not reach, so that is not a failure.
            var left = total - done;
            var why = Describe(exception).Replace(" Nothing was removed.", "", StringComparison.Ordinal);
            run.Record(done > 0 && exception.GetType().Name == "RateBudgetExceededException"
                ? new SyncStep(SyncSteps.Subscriptions, StepStatus.Succeeded, await CountSubscriptionsAsync(),
                    $"The subscriptions of {People(done)} of {total:N0} were read. The hourly request budget ran out, so the next import reads the other {People(left)} first.")
                : new SyncStep(SyncSteps.Subscriptions, StepStatus.Failed, done, done == 0
                    ? $"{why} What was read before is kept."
                    : $"The subscriptions of {People(done)} of {total:N0} were read and kept; those of {People(left)} were not. {why}"));
        }

        await db.SaveChangesAsync(CancellationToken.None);

        Task<int> CountSubscriptionsAsync() => db.Subscriptions.CountAsync(x => x.ConnectionId == connectionId, CancellationToken.None);
        static string People(int count) => count == 1 ? "1 person" : $"{count:N0} people";
    }

    /// <summary>How many have access to one workspace, and whether the scan or the workspace list said so.</summary>
    private readonly record struct AccessRead(int Grants, bool FromScan);

    /// <summary>
    /// Which source said who has access, in a sentence. Microsoft has said the workspace list will stop naming anyone,
    /// so the import shows whether the scan, the source that stays, is the one it is reading from.
    /// </summary>
    private static string? AccessSource(List<AccessRead> said, int workspaces)
    {
        if (said.Count == 0) return null;

        var scan = said.Count(x => x.FromScan);
        var list = said.Count - scan;
        var source = (scan, list) switch
        {
            (_, 0) => "Read from the metadata scan.",
            (0, _) => "Read with the workspace list. The metadata scan did not say who has access.",
            _ => $"Read from the metadata scan for {Workspaces(scan)} and with the workspace list for {list:N0}.",
        };

        var silent = workspaces - said.Count;
        return silent == 0 ? source : $"{source} For {Workspaces(silent)} neither said anything, so what was stored is kept.";

        static string Workspaces(int count) => count == 1 ? "1 workspace" : $"{count:N0} workspaces";
    }

    /// <summary>Makes the stored access of one workspace what the source lists. Returns how many have access.</summary>
    private int WriteAccess(Guid workspaceId, IReadOnlyList<WorkspaceAccessInfo> listed, Dictionary<(Guid WorkspaceId, string PrincipalId), WorkspaceAccess> stored)
    {
        // Access is the current truth, not history: whoever is no longer listed is dropped.
        var current = listed.Where(x => x.PrincipalId.Length > 0).DistinctBy(x => x.PrincipalId).ToList();
        foreach (var entry in current)
        {
            if (stored.TryGetValue((workspaceId, entry.PrincipalId), out var existing)) existing.Seen(entry);
            else db.WorkspaceAccess.Add(WorkspaceAccess.Create(workspaceId, entry));
        }

        foreach (var gone in stored.Values.Where(x => x.WorkspaceId == workspaceId && current.All(c => c.PrincipalId != x.PrincipalId)))
        {
            db.WorkspaceAccess.Remove(gone);
        }

        return current.Count;
    }

    private async Task WriteAsync(Connection connection, SyncRun run, List<WorkspaceInfo> batch, Dictionary<Guid, AccessRead> accessRead, CancellationToken cancellationToken)
    {
        var ids = batch.Select(x => x.Id).ToList();
        var workspaces = await db.Workspaces.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var reports = await db.Reports.Where(x => ids.Contains(x.WorkspaceId)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var models = await db.SemanticModels.Where(x => ids.Contains(x.WorkspaceId)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var access = (await db.WorkspaceAccess.Where(x => ids.Contains(x.WorkspaceId)).ToListAsync(cancellationToken))
            .ToDictionary(x => (x.WorkspaceId, x.PrincipalId));

        foreach (var info in batch)
        {
            if (workspaces.TryGetValue(info.Id, out var workspace)) workspace.Seen(info, run.Id);
            else db.Workspaces.Add(Workspace.Create(connection.Id, info, run.Id));

            foreach (var model in info.SemanticModels.DistinctBy(x => x.Id))
            {
                if (models.TryGetValue(model.Id, out var existing)) existing.Seen(model, run.Id);
                else db.SemanticModels.Add(SemanticModel.Create(info.Id, model, run.Id));
            }

            foreach (var report in info.Reports.DistinctBy(x => x.Id))
            {
                if (reports.TryGetValue(report.Id, out var existing)) existing.Seen(report, run.Id);
                else db.Reports.Add(Report.Create(info.Id, report, run.Id));
            }

            // A source that did not say who has access has not said that nobody has: what is stored stays.
            if (info.AccessKnown) accessRead[info.Id] = new AccessRead(WriteAccess(info.Id, info.Access, access), FromScan: false);
        }

        run.Progress(batch.Count, batch.Sum(x => x.Reports.Count), batch.Sum(x => x.SemanticModels.Count));
        await db.SaveChangesAsync(cancellationToken);

        // Keep memory flat on a large estate: only the run stays tracked between batches.
        db.ChangeTracker.Clear();
        db.Attach(run);
    }

    private async Task<int> MarkRemovedAsync(Guid connectionId, Guid runId, List<Guid> capacityIds, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var scoped = db.Workspaces.Where(x => x.ConnectionId == connectionId && capacityIds.Contains(x.CapacityId));

        var removed = await db.Reports
            .Where(x => x.RemovedAt == null && x.LastSeenRunId != runId && scoped.Any(w => w.Id == x.WorkspaceId))
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.RemovedAt, now), cancellationToken);

        removed += await db.SemanticModels
            .Where(x => x.RemovedAt == null && x.LastSeenRunId != runId && scoped.Any(w => w.Id == x.WorkspaceId))
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.RemovedAt, now), cancellationToken);

        removed += await scoped
            .Where(x => x.RemovedAt == null && x.LastSeenRunId != runId)
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.RemovedAt, now), cancellationToken);

        return removed;
    }

    private static string Describe(Exception exception) => exception switch
    {
        OperationCanceledException => "The import was stopped before it finished.",
        HttpRequestException or TaskCanceledException => "The source could not be reached. Nothing was removed.",
        _ when exception.GetType().Name == "RateBudgetExceededException" => "PBI-Ops's hourly request budget for this was used up. Nothing was removed. Try again later.",
        _ when exception.GetType().Name == "RequestFailedException" => "Power BI refused or failed this request. Nothing was removed. The server log has the details.",
        _ => $"The import stopped: {exception.GetType().Name}. Nothing was removed. The server log has the details.",
    };
}
