using System.Text.Json;
using System.Text.RegularExpressions;
using PbiOps.Core.Requests;

namespace PbiOps.PowerBi.Http;

/// <param name="Route">The route's name, as it appears on the API receipt.</param>
/// <param name="Reason">Why the request was refused.</param>
public readonly record struct RouteDecision(bool Allowed, string? Route, string? Reason)
{
    public static RouteDecision Allow(string route) => new(true, route, null);

    public static RouteDecision Refuse(string reason) => new(false, null, reason);
}

/// <summary>
/// Every request PBI-Ops may send to Microsoft, listed one by one. Anything
/// not listed here is refused: this is a list of what is allowed, not of what
/// is forbidden, so a route nobody thought about is refused by default.
///
/// Adding a line here widens what the product can do to a real tenant. Every
/// entry must be a read. The one POST is Microsoft's metadata scanner, which
/// prepares a snapshot and changes nothing in any workspace.
/// </summary>
public static partial class RouteAllowlist
{
    public const string PowerBiHost = "api.powerbi.com";
    public const string FabricHost = "api.fabric.microsoft.com";

    /// <summary>Microsoft's own limit for one scanner request.</summary>
    public const int MaxWorkspacesPerScan = 100;

    private delegate string? Check(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route);

    private sealed record Entry(string Name, HttpMethod Method, string Host, string[] Segments, Check Validate);

    private static readonly Entry[] Entries =
    [
        Route("capacities", HttpMethod.Get, PowerBiHost, "/v1.0/myorg/capacities", NoQuery),
        Route("admin/groups", HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/groups", Groups),
        Route("admin/capacities/{id}/refreshables", HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/capacities/{id}/refreshables", Refreshables),
        Route("admin/workspaces/getInfo", HttpMethod.Post, PowerBiHost, "/v1.0/myorg/admin/workspaces/getInfo", Scan),
        Route("admin/workspaces/scanStatus/{id}", HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/workspaces/scanStatus/{id}", NoQuery),
        Route("admin/workspaces/scanResult/{id}", HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/workspaces/scanResult/{id}", NoQuery),
        Route(ActivityEvents, HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/activityevents", Activity),
        Route(ReportDefinition, HttpMethod.Get, PowerBiHost, "/v1.0/myorg/groups/{id}/reports/{id}/Export", Definition),
        Route(UserSubscriptions, HttpMethod.Get, PowerBiHost, "/v1.0/myorg/admin/users/{id}/subscriptions", Subscriptions),
        Route("fabric/gateways", HttpMethod.Get, FabricHost, "/v1/gateways", ContinuationOnly),
        Route("fabric/connections", HttpMethod.Get, FabricHost, "/v1/connections", ContinuationOnly),
    ];

    /// <summary>The names of all allowed routes, for the rate budget and the documentation.</summary>
    public static IReadOnlyList<string> RouteNames { get; } = [.. Entries.Select(x => x.Name), GroupsProbe];

    /// <summary>The capability probe, which reads nothing. Counted separately from full inventory reads.</summary>
    public const string GroupsProbe = "admin/groups (probe)";

    /// <summary>Power BI's activity log, read for how often reports are opened.</summary>
    public const string ActivityEvents = "admin/activityevents";

    /// <summary>
    /// A report's file, read when an operator promotes a customer's paginated report to standard. The reader keeps it only
    /// when it is a report definition, which holds no data; a Power BI file, which can, is thrown away.
    /// </summary>
    public const string ReportDefinition = "groups/{id}/reports/{id}/Export";

    /// <summary>
    /// The email subscriptions one person owns, asked for by their ID in Microsoft Entra. Power BI has no list of every
    /// subscription, so this is the only way to read them. The reader keeps those on reports in scope and drops the rest.
    /// </summary>
    public const string UserSubscriptions = "admin/users/{id}/subscriptions";

    /// <summary>The only activity PBI-Ops asks the log for: a report was opened.</summary>
    public const string ViewReportFilter = "Activity eq 'viewreport'";

    public static RouteDecision Evaluate(HttpMethod method, Uri? uri, ReadOnlyMemory<byte> body, IReadScope scope)
    {
        if (uri is null || !uri.IsAbsoluteUri) return RouteDecision.Refuse("The request has no absolute address.");
        if (uri.Scheme != Uri.UriSchemeHttps) return RouteDecision.Refuse("Only HTTPS is allowed.");
        if (!uri.IsDefaultPort) return RouteDecision.Refuse("A non-standard port is not allowed.");
        if (!string.IsNullOrEmpty(uri.UserInfo)) return RouteDecision.Refuse("Credentials in the address are not allowed.");
        if (!string.IsNullOrEmpty(uri.Fragment)) return RouteDecision.Refuse("A fragment is not allowed.");

        // Judge the address as it was written. .NET tidies an address when it parses it (it resolves
        // "..", decodes some characters), so the tidy form alone would hide exactly the tricks to refuse.
        var written = uri.OriginalString;
        var end = written.IndexOfAny(['?', '#']);
        var writtenPath = (end < 0 ? written : written[..end])[(uri.Scheme.Length + 3)..];
        var path = uri.AbsolutePath;
        if (writtenPath.Contains('%') || writtenPath.Contains('\\') || writtenPath.Contains("..") || writtenPath.Contains("//")
            || writtenPath.Contains("/./") || path.Length > 1 && path.EndsWith('/')
            || !writtenPath.EndsWith(path, StringComparison.Ordinal))
        {
            return RouteDecision.Refuse("The path contains encoded, relative or empty segments.");
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQuery(uri.Query);
        if (query is null) return RouteDecision.Refuse("The query string is malformed or repeats a parameter.");

        foreach (var entry in Entries)
        {
            if (!string.Equals(entry.Host, uri.Host, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryMatch(entry.Segments, segments, out var ids)) continue;

            // The path is known. From here every failure is a refusal, never a fall-through to another entry.
            if (entry.Method != method) return RouteDecision.Refuse($"{method} is not allowed on this route.");
            if (entry.Method == HttpMethod.Get && !body.IsEmpty) return RouteDecision.Refuse("A GET must not carry a body.");

            var route = entry.Name;
            var problem = entry.Validate(query, ids, body, scope, ref route);
            return problem is null ? RouteDecision.Allow(route) : RouteDecision.Refuse(problem);
        }

        return RouteDecision.Refuse("This route is not on the allow-list.");
    }

    /// <summary>A path safe to store for a refused request: IDs and numbers are masked.</summary>
    public static string MaskPath(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return "(no address)";
        var path = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        // A segment holding an email address is masked like an ID: the receipt names no one.
        var masked = string.Join('/', path.Split('/').Select(s =>
            Guid.TryParse(s, out _) || IdLike().IsMatch(s) || s.Contains('@') || s.Contains("%40", StringComparison.Ordinal) ? "{id}" : s));
        return masked.Length <= 200 ? masked : masked[..200];
    }

    private static Entry Route(string name, HttpMethod method, string host, string template, Check validate) =>
        new(name, method, host, template.Split('/', StringSplitOptions.RemoveEmptyEntries), validate);

    private static bool TryMatch(string[] template, string[] segments, out List<Guid> ids)
    {
        ids = [];
        if (template.Length != segments.Length) return false;

        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == "{id}")
            {
                if (!Guid.TryParseExact(segments[i], "D", out var id)) return false;
                ids.Add(id);
            }
            else if (!string.Equals(template[i], segments[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string>? ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0) return null;
            string key, value;
            try
            {
                key = Uri.UnescapeDataString(pair[..separator].Replace('+', ' '));
                value = Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return null;
            }

            if (!result.TryAdd(key, value)) return null;
        }

        return result;
    }

    private static string? OnlyKeys(IReadOnlyDictionary<string, string> query, params string[] allowed)
    {
        var unknown = query.Keys.FirstOrDefault(k => !allowed.Contains(k, StringComparer.Ordinal));
        return unknown is null ? null : $"The query parameter '{unknown}' is not allowed on this route.";
    }

    private static string? Paging(IReadOnlyDictionary<string, string> query, int maxTop, bool topRequired)
    {
        if (query.TryGetValue("$top", out var top))
        {
            if (!int.TryParse(top, out var n) || n < 1 || n > maxTop) return $"$top must be between 1 and {maxTop}.";
        }
        else if (topRequired)
        {
            return "$top is required.";
        }

        if (query.TryGetValue("$skip", out var skip) && (!int.TryParse(skip, out var s) || s < 0)) return "$skip must be zero or more.";
        return null;
    }

    private static string? Expand(IReadOnlyDictionary<string, string> query, params string[] allowed)
    {
        if (!query.TryGetValue("$expand", out var expand)) return null;
        var parts = expand.Split(',');
        var unknown = parts.FirstOrDefault(p => !allowed.Contains(p, StringComparer.Ordinal));
        if (unknown is not null) return $"$expand may not include '{unknown}'.";
        return parts.Distinct().Count() == parts.Length ? null : "$expand repeats a value.";
    }

    private static string? NoQuery(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route) =>
        query.Count == 0 ? null : "This route takes no query parameters.";

    private static string? ContinuationOnly(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route) =>
        OnlyKeys(query, "continuationToken");

    private static string? Groups(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        var problem = OnlyKeys(query, "$top", "$skip", "$filter", "$expand")
            ?? Paging(query, maxTop: 5000, topRequired: true)
            ?? Expand(query, "reports", "datasets", "users");
        if (problem is not null) return problem;

        // The filter is not free text: it must name exactly one capacity, and nothing else may be asked.
        if (!query.TryGetValue("$filter", out var filter)) return "A capacity filter is required.";
        var match = CapacityFilter().Match(filter);
        if (!match.Success) return "The filter must be: capacityId eq '<id>', optionally followed by: and state eq 'Active'.";
        var capacityId = Guid.Parse(match.Groups["id"].Value);

        if (scope.AllowsCapacity(capacityId)) return null;

        // One request may name a capacity that is not in scope: the connection check's probe. It asks for
        // the all-zero capacity, which does not exist, so the answer is an empty list that proves the admin
        // API answers this identity without reading anything from any real capacity.
        if (capacityId == Guid.Empty && query["$top"] == "1" && !query.ContainsKey("$expand") && !query.ContainsKey("$skip"))
        {
            route = GroupsProbe;
            return null;
        }

        return "That capacity is outside the connection's scope.";
    }

    private static string? Refreshables(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        if (!scope.AllowsCapacity(ids[0])) return "That capacity is outside the connection's scope.";
        return OnlyKeys(query, "$top", "$skip", "$expand")
            ?? Paging(query, maxTop: 5000, topRequired: false)
            ?? Expand(query, "capacity", "group");
    }

    private static string? Scan(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        var problem = OnlyKeys(query, "lineage", "datasourceDetails", "getArtifactUsers", "datasetSchema", "datasetExpressions");
        if (problem is not null) return problem;

        foreach (var (key, value) in query)
        {
            if (value is not ("true" or "false")) return $"'{key}' must be true or false.";
        }

        // Schema and expression extraction would pull table definitions and query text. PBI-Ops has no use for them.
        if (query.GetValueOrDefault("datasetSchema") == "true" || query.GetValueOrDefault("datasetExpressions") == "true")
        {
            return "Schema and expression extraction are not allowed.";
        }

        if (body.IsEmpty) return "The scan request has no body.";

        List<Guid> workspaces = [];
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "The scan body must be an object.";

            foreach (var property in root.EnumerateObject())
            {
                if (property.Name != "workspaces") return $"The scan body may not contain '{property.Name}'.";
                if (property.Value.ValueKind != JsonValueKind.Array) return "'workspaces' must be a list.";

                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || !Guid.TryParseExact(item.GetString(), "D", out var id))
                    {
                        return "'workspaces' must contain only workspace IDs.";
                    }

                    workspaces.Add(id);
                }
            }
        }
        catch (JsonException)
        {
            return "The scan body is not valid JSON.";
        }

        if (workspaces.Count is < 1 or > MaxWorkspacesPerScan) return $"A scan must name between 1 and {MaxWorkspacesPerScan} workspaces.";
        if (workspaces.Distinct().Count() != workspaces.Count) return "The scan names a workspace twice.";
        return workspaces.All(scope.AllowsWorkspace) ? null : "The scan names a workspace outside the connection's scope.";
    }

    /// <summary>
    /// The activity log covers the whole tenant and cannot be limited to a capacity, so what it may be asked is
    /// narrowed instead: one UTC day at a time, and only reports being opened. Which events are kept, those of
    /// workspaces in scope, is decided by the reader, which keeps counts and nothing else.
    /// </summary>
    private static string? Activity(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        if (query.TryGetValue("continuationToken", out var token))
        {
            // The next page of a read that was allowed. Microsoft's token names that read; nothing else may ride along.
            if (query.Count != 1) return "A continuation takes nothing but its token.";
            return token.Trim('\'').Length is > 0 and <= 4096 ? null : "The continuation token is empty or too long.";
        }

        var problem = OnlyKeys(query, "startDateTime", "endDateTime", "$filter");
        if (problem is not null) return problem;
        if (query.Count != 3) return "Give startDateTime, endDateTime and the filter for opened reports.";
        if (query["$filter"] != ViewReportFilter) return $"The filter must be: {ViewReportFilter}.";

        var start = ActivityTime().Match(query["startDateTime"]);
        var end = ActivityTime().Match(query["endDateTime"]);
        if (!start.Success || !end.Success) return "Times must be quoted UTC times, for example '2026-01-31T00:00:00.000Z'.";
        if (start.Groups["day"].Value != end.Groups["day"].Value) return "The start and end must be on the same UTC day.";
        return string.CompareOrdinal(start.Groups["time"].Value, end.Groups["time"].Value) <= 0 ? null : "The end must not be before the start.";
    }

    /// <summary>
    /// A person is named by their ID only, never by an email address, so the address never travels in a URL. A person is
    /// not a capacity or a workspace and cannot be checked against the scope; what is kept of the answer is, by the reader.
    /// </summary>
    private static string? Subscriptions(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        if (ids[0] == Guid.Empty) return "A person must be named by their ID.";
        if (query.Count == 0) return null;
        if (query.Count != 1 || !query.TryGetValue("continuationToken", out var token)) return "Only a continuation token may follow.";
        return token.Length is > 0 and <= 4096 ? null : "The continuation token is empty or too long.";
    }

    private static string? Definition(IReadOnlyDictionary<string, string> query, IReadOnlyList<Guid> ids, ReadOnlyMemory<byte> body, IReadScope scope, ref string route)
    {
        if (!scope.AllowsWorkspace(ids[0])) return "That workspace is outside the connection's scope.";
        // No download options: asking for a report with its model, and the data in it, is not possible from here.
        return query.Count == 0 ? null : "This route takes no query parameters.";
    }

    [GeneratedRegex(@"^'(?<day>\d{4}-\d{2}-\d{2})T(?<time>\d{2}:\d{2}:\d{2}(\.\d{3})?)Z'$", RegexOptions.CultureInvariant)]
    private static partial Regex ActivityTime();

    [GeneratedRegex(@"^capacityId eq '(?<id>[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})'( and state eq 'Active')?$", RegexOptions.CultureInvariant)]
    private static partial Regex CapacityFilter();

    [GeneratedRegex(@"^[0-9a-fA-F-]{16,}$|^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex IdLike();
}
