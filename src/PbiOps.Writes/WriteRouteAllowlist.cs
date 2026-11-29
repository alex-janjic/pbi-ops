using System.Text.Json;
using PbiOps.PowerBi.Http;

namespace PbiOps.Writes;

/// <summary>
/// Every request the writer may send, listed one by one. Like the read
/// allow-list, this is a list of what is allowed: anything not listed is
/// refused, whatever its method. Every workspace, gateway and capacity a
/// request names must be in the write scope.
/// </summary>
public static class WriteRouteAllowlist
{
    /// <summary>An import carries a report file; everything else is small.</summary>
    internal const string ImportRoute = "groups/{ws}/imports";

    private static readonly RouteTable Table = new("This route is not on the write allow-list.", ["%40"],
    [
        // What the writer has to look up before it can act safely.
        RouteTable.Route("groups", HttpMethod.Get, "$filter", "$top", "$skip"),
        RouteTable.Route("groups/{ws}/reports", HttpMethod.Get),
        RouteTable.Route("groups/{ws}/datasets", HttpMethod.Get),
        RouteTable.Route("groups/{ws}/imports/{id}", HttpMethod.Get),
        RouteTable.Route("groups/{ws}/datasets/{id}/refreshSchedule", HttpMethod.Get),
        RouteTable.Route("groups/{ws}/reports/{id}/datasources", HttpMethod.Get),
        RouteTable.Route("gateways/{gw}", HttpMethod.Get),
        RouteTable.Route("gateways/{gw}/datasources", HttpMethod.Get),

        // Workspaces and access.
        RouteTable.Route("groups", HttpMethod.Post, "workspaceV2"),
        RouteTable.Route("groups/{ws}", HttpMethod.Delete),
        RouteTable.Route("groups/{ws}/AssignToCapacity", HttpMethod.Post) with { ChecksBody = true },
        RouteTable.Route("groups/{ws}/users", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/users", HttpMethod.Put),
        RouteTable.Route("groups/{ws}/users/{user}", HttpMethod.Delete),

        // Connections.
        RouteTable.Route("gateways/{gw}/datasources", HttpMethod.Post),
        RouteTable.Route("gateways/{gw}/datasources/{id}", HttpMethod.Delete),

        // Reports and semantic models.
        RouteTable.Route(ImportRoute, HttpMethod.Post, "datasetDisplayName", "nameConflict"),
        RouteTable.Route("groups/{ws}/reports/{id}", HttpMethod.Delete),
        RouteTable.Route("groups/{ws}/datasets/{id}", HttpMethod.Delete),
        RouteTable.Route("groups/{ws}/datasets/{id}/Default.TakeOver", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/datasets/{id}/Default.BindToGateway", HttpMethod.Post) with { ChecksBody = true },
        RouteTable.Route("groups/{ws}/reports/{id}/Default.TakeOver", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/reports/{id}/Default.BindToGateway", HttpMethod.Post) with { ChecksBody = true },
        RouteTable.Route("groups/{ws}/datasets/{id}/refreshes", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/datasets/{id}/refreshSchedule", HttpMethod.Patch),
    ]);

    /// <summary>The names of all routes a writer may use, for documentation and tests.</summary>
    public static IReadOnlyList<string> RouteNames => Table.RouteNames;

    public static RouteDecision Evaluate(HttpMethod method, Uri? uri, ReadOnlyMemory<byte> body, WriteScope scope) => Table.Evaluate(method, uri, body, scope);
}

/// <summary>
/// Every request the host actions may send: an embed token for one report, and
/// an export of one report. It is a list of its own. A writer carrying out a
/// plan cannot ask for a token, and whatever hands out tokens cannot change
/// anything.
/// </summary>
public static class HostRouteAllowlist
{
    // An export's ID is Microsoft's, and may hold "+", "/" and "=", which arrive encoded.
    private static readonly RouteTable Table = new("This route is not on the host allow-list.", ["%2B", "%2F", "%3D"],
    [
        RouteTable.Route("groups/{ws}/reports/{id}/GenerateToken", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/reports/{id}/ExportTo", HttpMethod.Post),
        RouteTable.Route("groups/{ws}/reports/{id}/exports/{export}", HttpMethod.Get),
        RouteTable.Route("groups/{ws}/reports/{id}/exports/{export}/file", HttpMethod.Get),
    ]);

    public static IReadOnlyList<string> RouteNames => Table.RouteNames;

    public static RouteDecision Evaluate(HttpMethod method, Uri? uri, ReadOnlyMemory<byte> body, WriteScope scope) => Table.Evaluate(method, uri, body, scope);
}

/// <summary>
/// A list of allowed routes and how a request is judged against it. This is a
/// list of what is allowed: anything not listed is refused, whatever its
/// method. Every workspace, gateway and capacity a request names must be in
/// the scope.
/// </summary>
internal sealed class RouteTable(string notListed, string[] allowedEscapes, RouteTable.Entry[] entries)
{
    private const string Prefix = "/v1.0/myorg";

    internal sealed record Entry(string Name, HttpMethod Method, string[] Segments, string[] Query, bool ChecksBody = false);

    internal static Entry Route(string template, HttpMethod method, params string[] query) => new(template, method, template.Split('/'), query);

    public IReadOnlyList<string> RouteNames { get; } = [.. entries.Select(x => $"{x.Method} {x.Name}")];

    private string Unescaped(string text) => allowedEscapes.Aggregate(text, (current, escape) => current.Replace(escape, "_", StringComparison.OrdinalIgnoreCase));

    public RouteDecision Evaluate(HttpMethod method, Uri? uri, ReadOnlyMemory<byte> body, WriteScope scope)
    {
        if (uri is null || !uri.IsAbsoluteUri) return RouteDecision.Refuse("The request has no absolute address.");
        if (uri.Scheme != Uri.UriSchemeHttps) return RouteDecision.Refuse("Only HTTPS is allowed.");
        if (!uri.IsDefaultPort) return RouteDecision.Refuse("A non-standard port is not allowed.");
        if (!string.IsNullOrEmpty(uri.UserInfo)) return RouteDecision.Refuse("Credentials in the address are not allowed.");
        if (!string.IsNullOrEmpty(uri.Fragment)) return RouteDecision.Refuse("A fragment is not allowed.");
        if (!string.Equals(uri.Host, RouteAllowlist.PowerBiHost, StringComparison.OrdinalIgnoreCase))
        {
            return RouteDecision.Refuse("Changes are only ever sent to the Power BI API.");
        }

        // Judge the address as it was written, as the read allow-list does.
        var written = uri.OriginalString;
        var end = written.IndexOfAny(['?', '#']);
        var writtenPath = (end < 0 ? written : written[..end])[(uri.Scheme.Length + 3)..];
        var path = uri.AbsolutePath;
        // Only the few encoded characters this list names are let through, and only where a segment takes them.
        if (Unescaped(writtenPath).Contains('%') || writtenPath.Contains('\\') || writtenPath.Contains("..")
            || writtenPath.Contains("//") || writtenPath.Contains("/./") || path.Length > 1 && path.EndsWith('/'))
        {
            return RouteDecision.Refuse("The path contains encoded, relative or empty segments.");
        }

        if (!path.StartsWith(Prefix + "/", StringComparison.Ordinal)) return RouteDecision.Refuse(notListed);
        var segments = path[(Prefix.Length + 1)..].Split('/');
        var query = ParseQuery(uri.Query);
        if (query is null) return RouteDecision.Refuse("The query string is malformed or repeats a parameter.");

        var pathKnown = false;
        foreach (var entry in entries)
        {
            if (!TryMatch(entry.Segments, segments, out var workspace, out var gateway)) continue;
            pathKnown = true;
            if (entry.Method != method) continue;

            if (method == HttpMethod.Get && !body.IsEmpty) return RouteDecision.Refuse("A GET must not carry a body.");
            if (query.Keys.FirstOrDefault(x => !entry.Query.Contains(x, StringComparer.Ordinal)) is { } extra)
            {
                return RouteDecision.Refuse($"The query parameter '{extra}' is not allowed on this route.");
            }

            if (workspace is { } workspaceId && !scope.AllowsWorkspace(workspaceId)) return RouteDecision.Refuse("That workspace is not in scope.");
            if (gateway is { } gatewayId && !scope.AllowsGateway(gatewayId)) return RouteDecision.Refuse("That gateway is not in scope.");
            if (entry.ChecksBody && CheckBody(entry.Name, body, scope) is { } problem) return RouteDecision.Refuse(problem);

            return RouteDecision.Allow(entry.Name);
        }

        return RouteDecision.Refuse(pathKnown ? $"{method} is not allowed on this route." : notListed);
    }

    private bool TryMatch(string[] template, string[] segments, out Guid? workspace, out Guid? gateway)
    {
        workspace = null;
        gateway = null;
        if (template.Length != segments.Length) return false;

        for (var i = 0; i < template.Length; i++)
        {
            switch (template[i])
            {
                case "{ws}" or "{gw}" or "{id}":
                    if (!Guid.TryParseExact(segments[i], "D", out var id)) return false;
                    if (template[i] == "{ws}") workspace = id;
                    else if (template[i] == "{gw}") gateway = id;
                    break;

                case "{user}" or "{export}":
                    // An email address, an object ID or an export's ID, and nothing that could be read as another path.
                    var value = Unescaped(segments[i]);
                    if (value.Length is 0 or > 500 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '_' or '-' or '+' or '=' or '~')) return false;
                    break;

                default:
                    if (!string.Equals(template[i], segments[i], StringComparison.Ordinal)) return false;
                    break;
            }
        }

        return true;
    }

    /// <summary>A body can name a capacity or a gateway too; those must be in scope like the ones in the address.</summary>
    private static string? CheckBody(string route, ReadOnlyMemory<byte> body, WriteScope scope)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "The request body is not an object.";

            if (route.EndsWith("AssignToCapacity", StringComparison.Ordinal))
            {
                return root.TryGetProperty("capacityId", out var capacity) && capacity.TryGetGuid(out var capacityId) && scope.AllowsCapacity(capacityId)
                    ? null
                    : "That capacity is not in scope.";
            }

            return root.TryGetProperty("gatewayObjectId", out var gateway) && gateway.TryGetGuid(out var gatewayId) && scope.AllowsGateway(gatewayId)
                ? null
                : "That gateway is not in scope.";
        }
        catch (JsonException)
        {
            return "The request body is not valid JSON.";
        }
    }

    private static Dictionary<string, string>? ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query) || query == "?") return result;

        foreach (var pair in query.TrimStart('?').Split('&'))
        {
            var at = pair.IndexOf('=');
            if (at <= 0) return null;
            if (!result.TryAdd(Uri.UnescapeDataString(pair[..at]), Uri.UnescapeDataString(pair[(at + 1)..]))) return null;
        }

        return result;
    }
}

/// <summary>
/// The gate every write passes. A request that is not on the write allow-list
/// or names something out of scope is never handed on.
/// </summary>
public sealed class WriteGuard(WriteScope scope, Func<HttpMethod, Uri?, ReadOnlyMemory<byte>, WriteScope, RouteDecision>? evaluate = null) : DelegatingHandler
{
    // The write allow-list unless another list is given: the host actions bring their own.
    private readonly Func<HttpMethod, Uri?, ReadOnlyMemory<byte>, WriteScope, RouteDecision> _evaluate = evaluate ?? WriteRouteAllowlist.Evaluate;

    /// <summary>Larger than any JSON body the writer sends. Report files are not read here.</summary>
    private const int MaxBodyBytes = 64 * 1024;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> body = default;
        var isFile = request.Content?.Headers.ContentType?.MediaType == "multipart/form-data";
        if (request.Content is not null && !isFile)
        {
            await request.Content.LoadIntoBufferAsync(MaxBodyBytes, cancellationToken);
            body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        var decision = _evaluate(request.Method, request.RequestUri, body, scope);
        if (decision.Allowed && isFile && !(request.Method == HttpMethod.Post && decision.Route == WriteRouteAllowlist.ImportRoute))
        {
            decision = RouteDecision.Refuse("A file may only be sent when publishing a report.");
        }

        if (!decision.Allowed)
        {
            throw new RequestRefusedException(decision.Reason!, request.Method, RouteAllowlist.MaskPath(request.RequestUri));
        }

        // The receipt names the route as the allow-list does, never the address itself, which can hold a person's email.
        ReceiptRoute.Name(request, decision.Route!);
        var response = await base.SendAsync(request, cancellationToken);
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
