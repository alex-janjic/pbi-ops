using PbiOps.Core.Requests;

namespace PbiOps.PowerBi.Http;

public sealed record MicrosoftHttpOptions
{
    public SnapshotMode SnapshotMode { get; init; } = SnapshotMode.Off;

    /// <summary>Where snapshots are kept. Required unless the mode is Off.</summary>
    public string? SnapshotDirectory { get; init; }
}

/// <summary>
/// The only place in the product where a connection to Microsoft is built.
/// Every request goes, in this order, through:
///   the receipt  -> records what happened, including refusals
///   the guard    -> refuses anything not on the allow-list or out of scope
///   the budget   -> refuses when the hourly budget is used up
///   the snapshot -> answers from a recording in replay mode
///   the network  -> never follows a redirect
/// </summary>
public static class MicrosoftHttp
{
    public static HttpMessageHandler CreateHandler(
        IReadScope scope, IRequestLedger ledger, TimeProvider time, MicrosoftHttpOptions options) =>
        CreateHandler(scope, ledger, time, options, CreateNetwork());

    /// <summary>For tests: the same chain over a stand-in for the network.</summary>
    internal static HttpMessageHandler CreateHandler(
        IReadScope scope, IRequestLedger ledger, TimeProvider time, MicrosoftHttpOptions options, HttpMessageHandler network)
    {
        if (options.SnapshotMode != SnapshotMode.Off && string.IsNullOrWhiteSpace(options.SnapshotDirectory))
        {
            throw new ArgumentException("A snapshot directory is required when recording or replaying.", nameof(options));
        }

        var replay = new ReplayHandler(options.SnapshotMode, options.SnapshotDirectory ?? "") { InnerHandler = network };
        var budget = new RateBudget(ledger, time) { InnerHandler = replay };
        var guard = new MicrosoftHttpGuard(scope) { InnerHandler = budget };
        return new LedgerHandler(ledger, time) { InnerHandler = guard };
    }

    /// <summary>
    /// The network itself, with nothing in front of it. Internal: the reading chain above wraps it in its
    /// guard, and the write assembly wraps it in its own. Nothing else can reach it.
    /// </summary>
    internal static HttpMessageHandler CreateNetwork() => new SocketsHttpHandler
    {
        // A redirect would go to an address the allow-list never checked.
        AllowAutoRedirect = false,
        // No ambient credentials, cookies or proxy credentials ride along.
        UseCookies = false,
        Credentials = null,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(15),
    };
}
