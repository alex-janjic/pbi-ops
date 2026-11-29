namespace PbiOps.Core.Requests;

public enum RequestOutcome
{
    /// <summary>Sent to Microsoft and answered.</summary>
    Sent,

    /// <summary>Answered from a recorded snapshot. Nothing was sent.</summary>
    Replayed,

    /// <summary>Not on the allow-list or outside the scope. Nothing was sent.</summary>
    Refused,

    /// <summary>PBI-Ops's own rate budget for the route was used up. Nothing was sent.</summary>
    OverBudget,

    /// <summary>Sent, but no answer came back.</summary>
    Failed,
}

/// <summary>
/// One line of the API receipt: a request PBI-Ops made, or tried to make, to
/// Microsoft. It holds no query string, no body and no token.
/// </summary>
public sealed class MicrosoftRequest
{
    public Guid Id { get; private set; }

    /// <summary>The tenant whose connection sent it. Each Microsoft tenant has its own limits, so budgets are counted per tenant.</summary>
    public Guid? ConnectionId { get; private set; }

    /// <summary>Marks the request as sent through this tenant's connection.</summary>
    public void SentFor(Guid connectionId) => ConnectionId = connectionId;

    public DateTimeOffset At { get; private set; }

    public string Method { get; private set; } = "";

    public string Host { get; private set; } = "";

    /// <summary>The route's name on the allow-list, or the path with IDs masked when it was refused.</summary>
    public string Route { get; private set; } = "";

    public RequestOutcome Outcome { get; private set; }

    /// <summary>The HTTP status, when an answer came back.</summary>
    public int? Status { get; private set; }

    public int DurationMs { get; private set; }

    /// <summary>Seconds Microsoft asked us to wait, on a 429.</summary>
    public int? RetryAfterSeconds { get; private set; }

    /// <summary>Microsoft's request ID, for support cases.</summary>
    public string? RequestId { get; private set; }

    /// <summary>Why it was refused or failed.</summary>
    public string? Reason { get; private set; }

    private MicrosoftRequest() { }

    public static MicrosoftRequest Create(
        DateTimeOffset at, string method, string host, string route, RequestOutcome outcome,
        int? status, int durationMs, int? retryAfterSeconds, string? requestId, string? reason) =>
        new()
        {
            Id = Guid.CreateVersion7(at),
            At = at,
            Method = method,
            Host = host,
            Route = route,
            Outcome = outcome,
            Status = status,
            DurationMs = durationMs,
            RetryAfterSeconds = retryAfterSeconds,
            RequestId = Truncate(requestId, 100),
            Reason = Truncate(reason, 500),
        };

    private static string? Truncate(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];
}

/// <summary>Where the API receipt is kept, and what the rate budget counts from.</summary>
public interface IRequestLedger
{
    /// <summary>The same ledger, kept and counted for one tenant's connection. Each Microsoft tenant has its own limits.</summary>
    IRequestLedger For(Guid connectionId) => this;

    Task RecordAsync(MicrosoftRequest request, CancellationToken cancellationToken);

    /// <summary>How many requests to the route were actually sent since the given time.</summary>
    Task<int> CountSentSinceAsync(string route, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>When Microsoft said the route may be called again, if it throttled us and that time has not passed.</summary>
    Task<DateTimeOffset?> GetThrottledUntilAsync(string route, DateTimeOffset now, CancellationToken cancellationToken);
}
