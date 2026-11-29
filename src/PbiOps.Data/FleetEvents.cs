using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PbiOps.Core.Alerts;
using PbiOps.Core.Changes;
using PbiOps.Core.Estate;
using PbiOps.Core.Findings;
using PbiOps.Core.Hosting;

namespace PbiOps.Data;

/// <summary>
/// Says what happened, to the addresses that asked to be told. An event is
/// written down as one delivery per address in the same database, so it is
/// never lost between happening and being sent; a background service sends them.
/// </summary>
public sealed class FleetEvents(FleetDbContext db, FindingsReader findings, FleetAlerts alerts, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Queues one event for every address that wants it. Returns how many deliveries were queued.</summary>
    public async Task<int> RaiseAsync(string @event, object data, CancellationToken cancellationToken, Guid? onlyWebhookId = null)
    {
        var webhooks = await db.Webhooks.AsNoTracking().ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var queued = 0;

        foreach (var webhook in webhooks.Where(x => (onlyWebhookId is null || x.Id == onlyWebhookId) && x.Wants(@event)))
        {
            var id = Guid.CreateVersion7(now);
            // The body is fixed here, once: every attempt sends these exact bytes.
            var payload = JsonSerializer.Serialize(new { id, @event, at = now, data }, Json);
            db.WebhookDeliveries.Add(WebhookDelivery.Create(webhook.Id, id, @event, payload, now));
            queued++;
        }

        if (queued > 0) await db.SaveChangesAsync(cancellationToken);
        return queued;
    }

    /// <summary>The customers there are right now, for comparing before and after an import.</summary>
    public Task<Dictionary<Guid, string>> CustomersAsync(Guid connectionId, CancellationToken cancellationToken) =>
        db.Customers.AsNoTracking().Where(x => x.ConnectionId == connectionId).ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);

    /// <summary>
    /// Takes the findings as they are now as the starting point, without telling anyone. Used when an
    /// operator's own ruling reshuffles them, such as confirming how workspaces map to customers: that
    /// is not news from the fleet, and must not be announced as such after the next import.
    /// </summary>
    public async Task RememberFindingsAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        await using var transaction = await OneAtATimeAsync(connectionId, cancellationToken);
        var snapshot = await findings.ReadAsync(cancellationToken);
        await db.KnownFindings.Where(x => x.ConnectionId == connectionId).ExecuteDeleteAsync(cancellationToken);
        db.KnownFindings.AddRange(snapshot.Open.Select(x => KnownFinding.Create(
            connectionId, x.Key, x.Rule, x.SubjectName, x.CustomerId is { } id ? snapshot.Facts.Customers.GetValueOrDefault(id) : null, x.Text)));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Lets one writer at a time at a connection's known findings, until the transaction ends. An import
    /// can finish while an operator confirms a rule; without this both would write down the same findings.
    /// </summary>
    private async Task<IDbContextTransaction> OneAtATimeAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var name = $"known_finding:{connectionId:N}";
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({name}, 0))", cancellationToken);
        return transaction;
    }

    /// <summary>
    /// After an import: says that it finished, which customers came and went, and which findings opened
    /// and which were resolved since the import before.
    /// </summary>
    /// <param name="customersAfter">
    /// The customers as the import left them. Anything an operator did after that, such as confirming the naming rule while
    /// the import was finishing, is not the import's news and is not announced as such.
    /// </param>
    public async Task ImportFinishedAsync(
        SyncRun run, IReadOnlyDictionary<Guid, string> customersBefore, IReadOnlyDictionary<Guid, string> customersAfter, CancellationToken cancellationToken)
    {
        var customersNow = customersAfter;
        await using var transaction = await OneAtATimeAsync(run.ConnectionId, cancellationToken);
        var snapshot = await findings.ReadAsync(cancellationToken);
        var open = snapshot.Open.ToDictionary(x => x.Key);
        var known = await db.KnownFindings.Where(x => x.ConnectionId == run.ConnectionId).ToListAsync(cancellationToken);
        var knownKeys = known.Select(x => x.Key).ToHashSet();

        var opened = open.Values.Where(x => !knownKeys.Contains(x.Key)).ToList();
        var resolved = known.Where(x => !open.ContainsKey(x.Key)).ToList();

        // What is open now is what the next import compares with, whether or not anyone is listening.
        db.KnownFindings.RemoveRange(resolved);
        db.KnownFindings.AddRange(opened.Select(x => KnownFinding.Create(
            run.ConnectionId, x.Key, x.Rule, x.SubjectName, x.CustomerId is { } id ? snapshot.Facts.Customers.GetValueOrDefault(id) : null, x.Text)));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Alerts hear only what is new: a finding that stays open is not said again after every import.
        if (opened.Count > 0 && await alerts.AnyAsync(cancellationToken))
        {
            await alerts.QueueAsync(AlertMessages.FindingsOpened(opened.Select(x => new OpenedFinding(
                x.Rule, x.CustomerId is { } id ? snapshot.Facts.Customers.GetValueOrDefault(id) : null, x.SubjectName, x.Text))), cancellationToken);
        }

        if (!await db.Webhooks.AnyAsync(cancellationToken)) return;

        await RaiseAsync(WebhookEvents.ImportFinished, new
        {
            runId = run.Id,
            status = run.Status.ToString(),
            run.Workspaces,
            run.Reports,
            run.SemanticModels,
            run.Removed,
            customers = customersNow.Count,
            findingsOpen = open.Count,
        }, cancellationToken);

        foreach (var (id, name) in customersNow.Where(x => !customersBefore.ContainsKey(x.Key)))
        {
            await RaiseAsync(WebhookEvents.CustomerAdded, new { id, key = name.ToLowerInvariant(), name }, cancellationToken);
        }

        foreach (var (id, name) in customersBefore.Where(x => !customersNow.ContainsKey(x.Key)))
        {
            await RaiseAsync(WebhookEvents.CustomerRemoved, new { id, key = name.ToLowerInvariant(), name }, cancellationToken);
        }

        // The very first import finds everything at once; telling an address about each of hundreds of findings helps no one.
        if (known.Count == 0 && opened.Count > 50) return;

        foreach (var finding in opened)
        {
            await RaiseAsync(WebhookEvents.FindingOpened, new
            {
                key = finding.Key,
                rule = finding.Rule,
                title = FindingRules.Titles[finding.Rule],
                severity = finding.Severity.ToString(),
                customer = finding.CustomerId is { } id ? snapshot.Facts.Customers.GetValueOrDefault(id)?.ToLowerInvariant() : null,
                subject = finding.SubjectName,
                text = finding.Text,
            }, cancellationToken);
        }

        foreach (var finding in resolved)
        {
            await RaiseAsync(WebhookEvents.FindingResolved, new
            {
                key = finding.Key,
                rule = finding.Rule,
                title = FindingRules.Titles.GetValueOrDefault(finding.Rule, finding.Rule),
                customer = finding.Customer?.ToLowerInvariant(),
                subject = finding.SubjectName,
            }, cancellationToken);
        }
    }

    /// <summary>An import stopped before it read the fleet. Only alerts are told; webhooks hear of imports that finish.</summary>
    public async Task ImportFailedAsync(string why, CancellationToken cancellationToken) =>
        await alerts.QueueAsync(AlertMessages.ImportFailed(why), cancellationToken);

    public async Task PlanFinishedAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await db.ChangePlans.AsNoTracking().Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == planId, cancellationToken);
        if (plan is null || plan.Status == PlanStatus.Running) return;

        // A plan that failed, or that paused because a step in a wave failed, is worth an alert. One stopped by a person is not.
        var failed = plan.Steps.Where(x => x.Status == ChangeStepStatus.Failed).OrderBy(x => x.Ordinal).ToList();
        if (plan.Status == PlanStatus.Failed || (plan.Status == PlanStatus.Paused && failed.Count > 0))
        {
            await alerts.QueueAsync(AlertMessages.PlanFailed(
                plan.Id,
                plan.Title,
                plan.Steps.Count,
                [.. failed.Select(x => $"{(x.CustomerName is { } customer ? customer + ", " : "")}{x.Summary}: {x.Error}")],
                plan.Detail), cancellationToken);
        }

        if (!await db.Webhooks.AnyAsync(cancellationToken)) return;

        await RaiseAsync(WebhookEvents.PlanFinished, new
        {
            id = plan.Id,
            kind = plan.Kind.ToString(),
            plan.Title,
            status = plan.Status.ToString(),
            steps = plan.Steps.Count,
            done = plan.Steps.Count(x => x.Status == ChangeStepStatus.Done),
            failed = plan.Steps.Count(x => x.Status == ChangeStepStatus.Failed),
            plan.Detail,
        }, cancellationToken);
    }
}
