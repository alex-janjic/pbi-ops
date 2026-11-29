using PbiOps.Core.Requests;

namespace PbiOps.PowerBi.Http;

/// <summary>
/// The gate every request to Microsoft passes. It asks the allow-list, and a
/// request that is not allowed is never handed on: the handlers below this
/// one, and the network, do not see it.
/// </summary>
public sealed class MicrosoftHttpGuard(IReadScope scope) : DelegatingHandler
{
    /// <summary>Larger than any scanner request can legitimately be.</summary>
    private const int MaxBodyBytes = 16 * 1024;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> body = default;
        if (request.Content is not null)
        {
            await request.Content.LoadIntoBufferAsync(MaxBodyBytes, cancellationToken);
            body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        var decision = RouteAllowlist.Evaluate(request.Method, request.RequestUri, body, scope);
        if (!decision.Allowed)
        {
            throw new RequestRefusedException(decision.Reason!, request.Method, RouteAllowlist.MaskPath(request.RequestUri));
        }

        request.Options.Set(RequestState.Route, decision.Route!);
        var response = await base.SendAsync(request, cancellationToken);

        // A redirect would send the next request somewhere the allow-list has not seen. Redirects are
        // never followed automatically (see MicrosoftHttp); one arriving here is treated as a refusal.
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new RequestRefusedException(
                "Microsoft answered with a redirect, which is not followed.", request.Method, RouteAllowlist.MaskPath(request.RequestUri));
        }

        return response;
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Use SendAsync. The guard has no synchronous path.");
}
