using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Requests;

namespace PbiOps.Data;

/// <summary>
/// Keeps the API receipt in PostgreSQL. Each call uses its own short-lived
/// database context, so a receipt line is saved whatever the caller is doing
/// with its own unit of work.
/// </summary>
public sealed class DbRequestLedger(IServiceScopeFactory scopes) : IRequestLedger
{
    /// <summary>The ledger of one tenant's connection: lines are kept for it, and its budgets counted from its own lines.</summary>
    public IRequestLedger For(Guid connectionId) => new TenantLedger(scopes, connectionId);

    public async Task RecordAsync(MicrosoftRequest request, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        db.MicrosoftRequests.Add(request);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> CountSentSinceAsync(string route, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        return await db.MicrosoftRequests.CountAsync(
            x => x.Route == route && x.Outcome == RequestOutcome.Sent && x.At >= since, cancellationToken);
    }

    public async Task<DateTimeOffset?> GetThrottledUntilAsync(string route, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        // Only the most recent answer matters: a later success means the throttle has lifted.
        var last = await db.MicrosoftRequests
            .Where(x => x.Route == route && x.Outcome == RequestOutcome.Sent)
            .OrderByDescending(x => x.At)
            .Select(x => new { x.At, x.Status, x.RetryAfterSeconds })
            .FirstOrDefaultAsync(cancellationToken);

        if (last is not { Status: 429, RetryAfterSeconds: { } seconds }) return null;
        var until = last.At.AddSeconds(seconds);
        return until > now ? until : null;
    }
}

/// <summary>One tenant's part of the API receipt. Microsoft counts its limits per Microsoft tenant, so PBI-Ops does too.</summary>
internal sealed class TenantLedger(IServiceScopeFactory scopes, Guid connectionId) : IRequestLedger
{
    public IRequestLedger For(Guid other) => other == connectionId ? this : new TenantLedger(scopes, other);

    public async Task RecordAsync(MicrosoftRequest request, CancellationToken cancellationToken)
    {
        request.SentFor(connectionId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        db.MicrosoftRequests.Add(request);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> CountSentSinceAsync(string route, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        return await db.MicrosoftRequests.IgnoreQueryFilters().CountAsync(
            x => x.ConnectionId == connectionId && x.Route == route && x.Outcome == RequestOutcome.Sent && x.At >= since, cancellationToken);
    }

    public async Task<DateTimeOffset?> GetThrottledUntilAsync(string route, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var last = await db.MicrosoftRequests.IgnoreQueryFilters()
            .Where(x => x.ConnectionId == connectionId && x.Route == route && x.Outcome == RequestOutcome.Sent)
            .OrderByDescending(x => x.At)
            .Select(x => new { x.At, x.Status, x.RetryAfterSeconds })
            .FirstOrDefaultAsync(cancellationToken);

        if (last is not { Status: 429, RetryAfterSeconds: { } seconds }) return null;
        var until = last.At.AddSeconds(seconds);
        return until > now ? until : null;
    }
}

