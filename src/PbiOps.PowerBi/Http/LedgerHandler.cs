using System.Diagnostics;
using PbiOps.Core.Requests;

namespace PbiOps.PowerBi.Http;

/// <summary>
/// Writes the API receipt. It sits outside the guard, so it records what was
/// sent and also what was refused. It stores the route's name, never the
/// query string, the body or a token.
/// </summary>
public sealed class LedgerHandler(IRequestLedger ledger, TimeProvider time) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var at = time.GetUtcNow();
        var started = Stopwatch.GetTimestamp();
        var method = request.Method.Method;
        var host = request.RequestUri is { IsAbsoluteUri: true } uri ? uri.Host : "(none)";

        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            var replayed = request.Options.TryGetValue(RequestState.Replayed, out var flag) && flag;

            await Record(
                replayed ? RequestOutcome.Replayed : RequestOutcome.Sent,
                RouteOf(request),
                (int)response.StatusCode,
                RetryAfterSeconds(response),
                response.Headers.TryGetValues("RequestId", out var ids) ? ids.FirstOrDefault() : null,
                reason: null);
            return response;
        }
        catch (RequestRefusedException refused)
        {
            await Record(RequestOutcome.Refused, RouteAllowlist.MaskPath(request.RequestUri), null, null, null, refused.Reason);
            throw;
        }
        catch (RateBudgetExceededException budget)
        {
            await Record(RequestOutcome.OverBudget, budget.Route, null, null, null, budget.Message);
            throw;
        }
        catch (SnapshotMissingException missing)
        {
            await Record(RequestOutcome.Refused, RouteOf(request), null, null, null, missing.Message);
            throw;
        }
        catch (HttpRequestException failed)
        {
            await Record(RequestOutcome.Failed, RouteOf(request), null, null, null, failed.Message);
            throw;
        }

        Task Record(RequestOutcome outcome, string route, int? status, int? retryAfter, string? requestId, string? reason) =>
            // The receipt must be written even when the caller has given up on the request.
            ledger.RecordAsync(
                MicrosoftRequest.Create(
                    at, method, host, route, outcome, status,
                    (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds, retryAfter, requestId, reason),
                CancellationToken.None);
    }

    private static string RouteOf(HttpRequestMessage request) =>
        request.Options.TryGetValue(RequestState.Route, out var route) ? route : RouteAllowlist.MaskPath(request.RequestUri);

    private int? RetryAfterSeconds(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null) return null;
        if (retryAfter.Delta is { } delta) return (int)Math.Ceiling(delta.TotalSeconds);
        if (retryAfter.Date is { } date) return Math.Max(0, (int)Math.Ceiling((date - time.GetUtcNow()).TotalSeconds));
        return null;
    }
}
