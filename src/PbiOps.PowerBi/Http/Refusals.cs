namespace PbiOps.PowerBi.Http;

/// <summary>The request was not on the allow-list or was outside the scope. It was not sent.</summary>
public sealed class RequestRefusedException(string reason, HttpMethod method, string maskedPath)
    : InvalidOperationException($"Refused {method} {maskedPath}: {reason}")
{
    public string Reason { get; } = reason;
}

/// <summary>PBI-Ops's own budget for a route is used up, or Microsoft asked us to wait. The request was not sent.</summary>
public sealed class RateBudgetExceededException(string route, DateTimeOffset retryAt, string reason)
    : InvalidOperationException($"Not sending {route}: {reason} Try again after {retryAt:u}.")
{
    public string Route { get; } = route;

    public DateTimeOffset RetryAt { get; } = retryAt;
}

/// <summary>Replay mode is on and no recorded answer exists for the request. It was not sent.</summary>
public sealed class SnapshotMissingException(string route, string file)
    : InvalidOperationException($"No recorded answer for {route} ({file}). Record a snapshot first.");

/// <summary>Lets a guard outside this assembly say what a request is called on the API receipt.</summary>
public static class ReceiptRoute
{
    /// <param name="route">The route's name on an allow-list. Never the address itself.</param>
    public static void Name(HttpRequestMessage request, string route) => request.Options.Set(RequestState.Route, route);
}

internal static class RequestState
{
    /// <summary>The allow-list name of the route, set by the guard.</summary>
    public static readonly HttpRequestOptionsKey<string> Route = new("pbiops.route");

    /// <summary>Set when the answer came from a snapshot.</summary>
    public static readonly HttpRequestOptionsKey<bool> Replayed = new("pbiops.replayed");
}
