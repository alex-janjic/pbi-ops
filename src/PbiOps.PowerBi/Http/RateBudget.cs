using PbiOps.Core.Requests;

namespace PbiOps.PowerBi.Http;

/// <summary>
/// Keeps PBI-Ops well inside Microsoft's limits, which are counted for the
/// whole tenant and shared with every other tool. Each route gets an hourly
/// budget far below the documented limit. The count comes from the API
/// receipt in the database, so it survives a restart.
/// </summary>
public sealed class RateBudget(IRequestLedger ledger, TimeProvider time) : DelegatingHandler
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>
    /// Requests per hour, per route. Microsoft's documented tenant-wide limits are in the comments;
    /// a route missing from this table gets the default.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> PerHour = new Dictionary<string, int>
    {
        ["admin/groups"] = 20,                              // Microsoft: 50 per hour
        [RouteAllowlist.GroupsProbe] = 10,                  // counts against the same 50
        ["admin/capacities/{id}/refreshables"] = 40,        // Microsoft: 200 per hour
        ["admin/workspaces/getInfo"] = 60,                  // Microsoft: 500 per hour
        ["admin/workspaces/scanStatus/{id}"] = 600,         // polling while a scan runs
        ["admin/workspaces/scanResult/{id}"] = 60,          // Microsoft: 500 per hour
        [RouteAllowlist.ActivityEvents] = 100,              // Microsoft: 200 per hour
        [RouteAllowlist.ReportDefinition] = 20,             // one per promotion, by a person
        [RouteAllowlist.UserSubscriptions] = 100,           // Microsoft: 200 per hour
    };

    public const int DefaultPerHour = 120;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The guard runs first and always names the route. Without a name nothing is sent.
        if (!request.Options.TryGetValue(RequestState.Route, out var route))
        {
            throw new InvalidOperationException("A request reached the rate budget without passing the guard.");
        }

        var now = time.GetUtcNow();

        if (await ledger.GetThrottledUntilAsync(route, now, cancellationToken) is { } until)
        {
            throw new RateBudgetExceededException(route, until, "Microsoft asked us to wait.");
        }

        var limit = PerHour.GetValueOrDefault(route, DefaultPerHour);
        var used = await ledger.CountSentSinceAsync(route, now - Window, cancellationToken);
        if (used >= limit)
        {
            throw new RateBudgetExceededException(route, now + Window, $"The budget of {limit} requests per hour is used up.");
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
