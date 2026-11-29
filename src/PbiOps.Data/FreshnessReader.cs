using Microsoft.EntityFrameworkCore;
using PbiOps.Core.Customers;
using PbiOps.Core.Freshness;

namespace PbiOps.Data;

/// <summary>Whether the promise was kept, over the record of past imports.</summary>
/// <param name="Looks">How many times an import looked at a customer whose data age could be told.</param>
/// <param name="Kept">Of those, how many found every counted model within its promise.</param>
public sealed record FreshnessRecord(int Looks, int Kept)
{
    /// <summary>The share kept, from 0 to 1. Null when nothing was looked at.</summary>
    public double? Share => Looks == 0 ? null : (double)Kept / Looks;
}

/// <summary>One model name that refreshes somewhere in the fleet, and the promise it is held to.</summary>
/// <param name="Customers">How many customers have it with a refresh record.</param>
/// <param name="MedianAgeHours">How old its data typically is now, across those customers. Null when no success was seen.</param>
/// <param name="Hours">Its own promise. Null when it has none and is held to the fleet's, or is not counted.</param>
/// <param name="Counted">False when it is left out of freshness altogether.</param>
public sealed record ModelPromiseInfo(string Name, int Customers, double? MedianAgeHours, int? Hours, bool Counted);

/// <param name="Customers">Every customer, with how fresh its data is now.</param>
/// <param name="Record">How often the promise was kept across the fleet in the last 30 days.</param>
/// <param name="ByCustomer">The same, customer by customer.</param>
/// <param name="Models">Every model name that refreshes, with the promise it is held to.</param>
public sealed record FleetFreshness(
    int PromiseHours, IReadOnlyList<CustomerFreshness> Customers, FreshnessRecord Record, IReadOnlyDictionary<Guid, FreshnessRecord> ByCustomer,
    IReadOnlyList<ModelPromiseInfo> Models);

/// <summary>
/// How old each customer's data is. It is read where the customer's own users are: in the environment furthest along the
/// way releases are promoted, usually production. A test copy that is left to go stale breaks no promise. Each model is
/// held to its own promise where it has one, and to the fleet's otherwise.
/// </summary>
public sealed class FreshnessReader(FleetDbContext db, TimeProvider time)
{
    public async Task<int> PromiseHoursAsync(CancellationToken cancellationToken) =>
        await db.Connections.AsNoTracking().OrderBy(x => x.CreatedAt).Select(x => (int?)x.FreshnessHours).FirstOrDefaultAsync(cancellationToken)
        ?? FreshnessPromise.DefaultHours;

    /// <summary>The promises models have of their own, by name in any spelling. A null value means the model is not counted.</summary>
    public async Task<Dictionary<string, int?>> OwnPromisesAsync(CancellationToken cancellationToken) =>
        (await db.ModelPromises.AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(x => x.Name, x => x.Hours, StringComparer.OrdinalIgnoreCase);

    private static int? Resolve(string name, IReadOnlyDictionary<string, int?> own, int fleet) => own.TryGetValue(name, out var hours) ? hours : fleet;

    /// <summary>Every customer's models that count for freshness, in the environment its users are in, with their promises.</summary>
    private async Task<Dictionary<Guid, List<ModelRefresh>>> ModelsAsync(int promiseHours, IReadOnlyDictionary<string, int?> promises, CancellationToken cancellationToken)
    {
        var order = await db.Connections.AsNoTracking().Select(x => x.EnvironmentOrder).FirstOrDefaultAsync(cancellationToken) ?? [];
        var workspaces = await db.Workspaces.AsNoTracking().Where(x => x.RemovedAt == null && x.CustomerId != null)
            .Select(x => new { x.Id, CustomerId = x.CustomerId!.Value, x.Environment }).ToListAsync(cancellationToken);
        var environments = EnvironmentOrder.Sort(workspaces.Select(x => x.Environment), order).ToList();

        var ids = workspaces.Select(x => x.Id).ToList();
        var models = (await db.SemanticModels.AsNoTracking().Where(x => x.RemovedAt == null && ids.Contains(x.WorkspaceId))
            .Select(x => new { x.Id, x.Name, x.WorkspaceId, x.LastRefreshStatus, x.LastSucceededAt }).ToListAsync(cancellationToken))
            .ToLookup(x => x.WorkspaceId);

        var customers = await db.Customers.AsNoTracking().Select(x => x.Id).ToListAsync(cancellationToken);
        var byCustomer = workspaces.ToLookup(x => x.CustomerId);
        return customers.ToDictionary(customerId => customerId, customerId =>
        {
            var theirs = byCustomer[customerId].ToList();
            // The last environment it is in, by the fleet's order. Where environments are not used, every workspace counts.
            var last = theirs.Select(x => x.Environment).Where(x => x is not null)
                .OrderBy(x => environments.FindIndex(e => string.Equals(e, x, StringComparison.OrdinalIgnoreCase))).LastOrDefault();
            return theirs.Where(x => last is null || string.Equals(x.Environment, last, StringComparison.OrdinalIgnoreCase))
                .SelectMany(w => models[w.Id])
                .Select(m => new ModelRefresh(m.Id, m.Name, m.LastRefreshStatus is not null, m.LastSucceededAt, Resolve(m.Name, promises, promiseHours)))
                .ToList();
        });
    }

    /// <summary>Every customer's freshness now.</summary>
    public async Task<IReadOnlyList<CustomerFreshness>> NowAsync(int promiseHours, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var models = await ModelsAsync(promiseHours, await OwnPromisesAsync(cancellationToken), cancellationToken);
        return [.. models.Select(x => FreshnessRules.Of(x.Key, x.Value, now))];
    }

    public async Task<FleetFreshness> FleetAsync(CancellationToken cancellationToken)
    {
        var promise = await PromiseHoursAsync(cancellationToken);
        var own = await OwnPromisesAsync(cancellationToken);
        var now = time.GetUtcNow();
        var models = await ModelsAsync(promise, own, cancellationToken);
        var customers = models.Select(x => FreshnessRules.Of(x.Key, x.Value, now)).ToList();

        // Whether the promise was kept is counted against the promises as they are now, so changing one re-reads the record.
        var since = now.AddDays(-FreshnessPromise.RecordDays);
        var samples = await db.FreshnessSamples.AsNoTracking().Where(x => x.At >= since)
            .Select(x => new { x.RunId, x.CustomerId, x.ModelName, x.AgeMinutes }).ToListAsync(cancellationToken);

        var looks = new Dictionary<Guid, (int Looks, int Kept)>();
        foreach (var look in samples.GroupBy(x => (x.RunId, x.CustomerId)))
        {
            bool? kept;
            if (look.Any(x => x.ModelName is null))
            {
                // Noted before models had promises of their own: the customer's oldest model, against the fleet's promise.
                var age = look.First().AgeMinutes;
                kept = age is null ? null : age <= promise * 60;
            }
            else
            {
                var counted = look.Select(x => (x.AgeMinutes, Promise: Resolve(x.ModelName!, own, promise))).Where(x => x.Promise is > 0).ToList();
                kept = counted.Count == 0 ? null
                    : counted.Any(x => x.AgeMinutes > x.Promise * 60) ? false
                    : counted.Any(x => x.AgeMinutes is null) ? null
                    : true;
            }

            if (kept is null) continue;
            var sum = looks.GetValueOrDefault(look.Key.CustomerId);
            looks[look.Key.CustomerId] = (sum.Looks + 1, sum.Kept + (kept.Value ? 1 : 0));
        }

        var byCustomer = looks.ToDictionary(x => x.Key, x => new FreshnessRecord(x.Value.Looks, x.Value.Kept));
        var known = customers.Select(x => x.CustomerId).ToHashSet();
        var fleet = new FreshnessRecord(
            looks.Where(x => known.Contains(x.Key)).Sum(x => x.Value.Looks), looks.Where(x => known.Contains(x.Key)).Sum(x => x.Value.Kept));

        // Every model name that refreshes, with how old it typically is and what it is held to.
        var names = models.Values.SelectMany(x => x).Where(x => x.HasRecord)
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ages = g.Where(x => x.LastSucceededAt is not null).Select(x => (now - x.LastSucceededAt!.Value).TotalHours).Order().ToList();
                var hasOwn = own.TryGetValue(g.Key, out var hours);
                return new ModelPromiseInfo(
                    g.First().Name, g.Count(), ages.Count == 0 ? null : Math.Round(ages[ages.Count / 2], 1),
                    hasOwn ? hours : null, !hasOwn || hours is not null);
            })
            .OrderByDescending(x => x.Customers).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new FleetFreshness(promise, customers, fleet, byCustomer, names);
    }

    /// <summary>Notes how old every customer's models are, as an import finds them. Notes older than three months are let go.</summary>
    public async Task RecordAsync(Guid runId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        // Every model with a refresh record is noted, counted or not, so a later change of promise can re-read the record.
        var models = await ModelsAsync(await PromiseHoursAsync(cancellationToken), new Dictionary<string, int?>(), cancellationToken);
        db.FreshnessSamples.AddRange(models.SelectMany(x => x.Value.Where(m => m.HasRecord)
            .Select(m => FreshnessSample.Create(runId, now, x.Key, m.Name, m.LastSucceededAt))));
        await db.SaveChangesAsync(cancellationToken);
        await db.FreshnessSamples.Where(x => x.At < now.AddDays(-FreshnessPromise.KeepDays)).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>Sets a model's own promise. Hours null and counted true takes it back to the fleet's promise.</summary>
    public async Task SetModelPromiseAsync(string name, int? hours, bool counted, CancellationToken cancellationToken)
    {
        var existing = await db.ModelPromises.SingleOrDefaultAsync(x => x.Name.ToLower() == name.ToLower(), cancellationToken);
        if (counted && hours is null)
        {
            if (existing is not null) db.ModelPromises.Remove(existing);
        }
        else if (existing is null)
        {
            db.ModelPromises.Add(ModelPromise.Create(name, counted ? hours : null, time.GetUtcNow()));
        }
        else
        {
            existing.Change(counted ? hours : null, time.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
