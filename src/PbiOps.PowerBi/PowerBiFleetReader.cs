using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Microsoft.PowerBI.Api;
using Microsoft.PowerBI.Api.Models;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.Core.Usage;
using PbiOps.PowerBi.Http;
using WorkspaceInfo = PbiOps.Core.Fleet.WorkspaceInfo;

namespace PbiOps.PowerBi;

/// <summary>
/// Reads a real Power BI estate. Power BI calls go through Microsoft's SDK and
/// Fabric calls through a plain client; both send over the guarded handler it
/// is given, so nothing here can reach Microsoft except by the allow-list.
/// </summary>
public sealed class PowerBiFleetReader : IFleetReader
{
    public const string PowerBiScope = "https://analysis.windows.net/powerbi/api/.default";
    public const string FabricScope = "https://api.fabric.microsoft.com/.default";

    /// <summary>Workspaces per inventory request. Each request carries the reports and models of that many workspaces.</summary>
    internal const int PageSize = 100;

    private static readonly Uri PowerBiBase = new($"https://{RouteAllowlist.PowerBiHost}");
    private static readonly Uri FabricBase = new($"https://{RouteAllowlist.FabricHost}/v1/");

    private readonly TokenCredential _credential;
    private readonly IReadScope _scope;
    private readonly HttpClient _http;
    private readonly PowerBIClient _powerBi;

    // True until Microsoft refuses to list users with workspaces. From then on this reader does not ask for them there.
    private bool _usersListed = true;

    /// <param name="guardedHandler">Must come from <see cref="MicrosoftHttp"/>. The reader takes ownership of it.</param>
    public PowerBiFleetReader(TokenCredential credential, IReadScope scope, HttpMessageHandler guardedHandler)
    {
        _credential = credential;
        _scope = scope;
        _http = new HttpClient(guardedHandler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(100) };

        var options = new PowerBIClientOptions { Transport = new HttpClientTransport(_http) };
        // The rate budget decides when to try again; the SDK must not retry on its own.
        options.Retry.MaxRetries = 0;
        options.Diagnostics.IsTelemetryEnabled = false;
        options.Diagnostics.IsLoggingContentEnabled = false;
        options.Diagnostics.IsDistributedTracingEnabled = false;
        _powerBi = new PowerBIClient(credential, PowerBiBase, null, options);
    }

    public void Dispose() => _http.Dispose();

    public async Task<IReadOnlyList<CapabilityResult>> CheckAsync(CancellationToken cancellationToken)
    {
        var results = new List<CapabilityResult>();

        var signIn = await Try(Capability.SignIn, async () =>
        {
            await _credential.GetTokenAsync(new TokenRequestContext([PowerBiScope]), cancellationToken);
            return "A token was issued.";
        });
        results.Add(signIn);

        if (signIn.Status != CapabilityStatus.Ok)
        {
            // Without a token every other check would fail for the same reason. Say so once.
            results.AddRange(Capability.All.Where(key => key != Capability.SignIn)
                .Select(key => new CapabilityResult(key, CapabilityStatus.Unknown, "Needs a working sign-in first.")));
            return results;
        }

        results.Add(await Try(Capability.Capacities, async () =>
        {
            var capacities = await GetCapacitiesAsync(cancellationToken);
            return capacities.Count == 1 ? "1 capacity is visible." : $"{capacities.Count} capacities are visible.";
        }));

        // Ask for the workspaces of a capacity that does not exist. The answer is empty, and getting one at
        // all shows the admin API accepts this identity. Nothing is read from any real capacity.
        results.Add(await Try(Capability.Inventory, async () =>
        {
            await _powerBi.Groups.GetGroupsAsAdminAsync(1, null, CapacityFilter(Guid.Empty, activeOnly: false), null, cancellationToken);
            return "The admin API answers.";
        }));

        results.Add(await Try(Capability.Gateways, async () =>
        {
            var count = await CountFabricAsync("gateways", cancellationToken);
            return count == 1 ? "1 gateway is visible." : $"{count} gateways are visible.";
        }));

        results.Add(await Try(Capability.Connections, async () =>
        {
            var count = await CountFabricAsync("connections", cancellationToken);
            return count == 1 ? "1 connection is visible." : $"{count} connections are visible.";
        }));

        return results;
    }

    public async Task<IReadOnlyList<CapacityInfo>> GetCapacitiesAsync(CancellationToken cancellationToken)
    {
        Capacities response = await _powerBi.Capacities.GetCapacitiesAsync(cancellationToken);
        return [.. response.Value.Select(x => new CapacityInfo(
            x.Id, x.DisplayName ?? "", x.Sku ?? "", x.Region ?? "", x.State.ToString(), WorkspaceCount: null,
            // By name, so a value the source adds later is read as "not said" and never as a right.
            Enum.TryParse<CapacityRight>(x.CapacityUserAccessRight.ToString(), ignoreCase: true, out var right) && Enum.IsDefined(right) ? right : null))];
    }

    public async IAsyncEnumerable<WorkspaceInfo> GetWorkspacesAsync(
        IReadOnlyCollection<Guid> capacityIds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var capacityId in capacityIds.Distinct().Where(_scope.AllowsCapacity))
        {
            for (var skip = 0; ; skip += PageSize)
            {
                var page = await ListAsync(capacityId, skip, cancellationToken);

                // Microsoft has said it will stop listing users here, and marks the field as an empty value. A page on which
                // no workspace has anyone says nothing about access; it does not say that everyone has left.
                var accessKnown = page.Value.Any(x => x.Users is { Count: > 0 });

                foreach (var group in page.Value)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Never trust a filter alone: drop anything Microsoft returns for another capacity.
                    if (group.CapacityId != capacityId) continue;
                    yield return ToWorkspace(group, capacityId, accessKnown);
                }

                if (page.Value.Count < PageSize) break;
            }
        }
    }

    public async Task<IReadOnlyList<GatewayInfo>> GetGatewaysAsync(CancellationToken cancellationToken)
    {
        var gateways = new List<GatewayInfo>();
        await foreach (var item in FabricListAsync("gateways", cancellationToken))
        {
            if (Id(item, "id") is { } id) gateways.Add(new GatewayInfo(id, Text(item, "displayName") ?? "", Text(item, "type") ?? ""));
        }

        return gateways;
    }

    public async Task<IReadOnlyList<DataConnectionInfo>> GetConnectionsAsync(CancellationToken cancellationToken)
    {
        var connections = new List<DataConnectionInfo>();
        await foreach (var item in FabricListAsync("connections", cancellationToken))
        {
            if (Id(item, "id") is not { } id) continue;
            var details = Object(item, "connectionDetails");
            // Only the kind of credential is read. Microsoft never returns the secret, and nothing here asks for it.
            connections.Add(new DataConnectionInfo(
                id, Id(item, "gatewayId"), Text(item, "displayName") ?? "", Text(details, "type") ?? "", Text(details, "path"),
                Text(Object(item, "credentialDetails"), "credentialType"), Text(item, "connectivityType")));
        }

        return connections;
    }

    /// <summary>
    /// One page of the workspace list. Users are asked for with it while Microsoft still accepts that; the day it
    /// refuses, the list is asked for without them, and access comes from the scan alone.
    /// </summary>
    private async Task<AdminGroups> ListAsync(Guid capacityId, int skip, CancellationToken cancellationToken)
    {
        async Task<AdminGroups> Ask(string expand) => await _powerBi.Groups.GetGroupsAsAdminAsync(
            PageSize, expand, CapacityFilter(capacityId, activeOnly: true), skip == 0 ? null : skip, cancellationToken);

        if (!_usersListed) return await Ask("reports,datasets");

        try
        {
            return await Ask("reports,datasets,users");
        }
        catch (RequestFailedException refused) when (refused.Status == 400)
        {
            _usersListed = false;
            return await Ask("reports,datasets");
        }
    }

    public async Task<EstateScan> ScanAsync(IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var result = new List<ModelDatasourceInfo>();
        var access = new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>>();

        // Microsoft's scanner takes at most 100 workspaces per request, and only workspaces in scope may be named.
        foreach (var chunk in workspaceIds.Distinct().Where(_scope.AllowsWorkspace).Chunk(RouteAllowlist.MaxWorkspacesPerScan))
        {
            // The body is nothing but workspace IDs, written out by hand so its exact shape is plain to see.
            var body = "{\"workspaces\":[" + string.Join(',', chunk.Select(x => $"\"{x:D}\"")) + "]}";
            using var started = await SendPowerBiAsync(
                HttpMethod.Post, "admin/workspaces/getInfo?lineage=true&datasourceDetails=true&getArtifactUsers=true", body, cancellationToken);
            var scanId = Id(started.RootElement, "id") ?? throw new RequestFailedException("The scanner did not return a scan ID.");

            // The scan runs on Microsoft's side; ask until it is done. Two minutes is far more than 100 workspaces need.
            for (var attempt = 0; ; attempt++)
            {
                using var status = await SendPowerBiAsync(HttpMethod.Get, $"admin/workspaces/scanStatus/{scanId:D}", null, cancellationToken);
                var state = Text(status.RootElement, "status");
                if (state == "Succeeded") break;
                if (state is not ("NotStarted" or "Running") || attempt >= 60) throw new RequestFailedException($"The metadata scan ended as '{state ?? "unknown"}'.");
                await Task.Delay(ScanPollInterval, cancellationToken);
            }

            using var scan = await SendPowerBiAsync(HttpMethod.Get, $"admin/workspaces/scanResult/{scanId:D}", null, cancellationToken);

            var instances = new Dictionary<Guid, JsonElement>();
            foreach (var instance in Array(scan.RootElement, "datasourceInstances"))
            {
                if (Id(instance, "datasourceId") is { } id) instances[id] = instance;
            }

            var asked = chunk.ToHashSet();
            var users = new Dictionary<Guid, IReadOnlyList<WorkspaceAccessInfo>>();
            foreach (var workspace in Array(scan.RootElement, "workspaces"))
            {
                // Keep only what was asked for, whatever comes back.
                if (Id(workspace, "id") is not { } workspaceId || !asked.Contains(workspaceId)) continue;

                // Who has access to the workspace. Who may open a single report or model comes with it and is not read.
                users[workspaceId] = [.. Array(workspace, "users").Select(x => Access(
                    Text(x, "identifier"), Text(x, "graphId"), Text(x, "displayName"), Text(x, "emailAddress"),
                    Text(x, "principalType"), Text(x, "groupUserAccessRight")))];

                foreach (var dataset in Array(workspace, "datasets"))
                {
                    if (Id(dataset, "id") is not { } modelId) continue;
                    foreach (var usage in Array(dataset, "datasourceUsages"))
                    {
                        if (Id(usage, "datasourceInstanceId") is not { } datasourceId || !instances.TryGetValue(datasourceId, out var instance)) continue;
                        var details = Object(instance, "connectionDetails");
                        result.Add(new ModelDatasourceInfo(
                            modelId, datasourceId, Id(instance, "gatewayId"), Text(instance, "datasourceType") ?? "",
                            Text(details, "server"), Text(details, "database")));
                    }
                }
            }

            // As with the list: a scan in which no workspace has anyone has not spoken of access at all.
            if (users.Values.Any(x => x.Count > 0))
            {
                foreach (var (workspaceId, listed) in users) access[workspaceId] = listed;
            }
        }

        return new EstateScan(result, access);
    }

    /// <summary>One entry of a workspace's access, read the same way wherever it was listed.</summary>
    private static WorkspaceAccessInfo Access(string? identifier, string? graphId, string? displayName, string? email, string? principalType, string? right) =>
        new(
            identifier ?? graphId ?? "",
            displayName ?? email ?? identifier ?? "",
            principalType switch { "App" => PrincipalKind.App, "Group" => PrincipalKind.Group, _ => PrincipalKind.User },
            right ?? "",
            Guid.TryParse(graphId, out var entraId) ? entraId : null);

    public async Task<IReadOnlyList<RefreshInfo>> GetRefreshStatesAsync(IReadOnlyCollection<Guid> capacityIds, CancellationToken cancellationToken)
    {
        var result = new List<RefreshInfo>();
        foreach (var capacityId in capacityIds.Distinct().Where(_scope.AllowsCapacity))
        {
            using var page = await SendPowerBiAsync(
                HttpMethod.Get, $"admin/capacities/{capacityId:D}/refreshables?$top={RefreshablesPageSize}", null, cancellationToken);

            foreach (var item in Array(page.RootElement, "value"))
            {
                if (Id(item, "id") is not { } modelId) continue;
                var last = Object(item, "lastRefresh");
                result.Add(new RefreshInfo(
                    modelId, Text(last, "status"), Time(last, "startTime"), Time(last, "endTime"),
                    Object(item, "refreshSchedule") is { ValueKind: JsonValueKind.Object } schedule && schedule.TryGetProperty("enabled", out var enabled)
                        ? enabled.ValueKind == JsonValueKind.True
                        : null));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<ReportViews>> GetReportViewsAsync(DateOnly day, IReadOnlyCollection<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var wanted = workspaceIds.Where(_scope.AllowsWorkspace).ToHashSet();
        if (wanted.Count == 0) return [];

        // The log covers the whole tenant. Events of workspaces in scope are counted; the rest are dropped as they are read.
        // Who opened a report is used only to count people per report, in memory, and is gone when this method returns.
        var counts = new Dictionary<Guid, (Guid WorkspaceId, int Views, HashSet<string> People)>();

        static string Quoted(string value) => Uri.EscapeDataString($"'{value}'");
        var date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        string? next = $"admin/activityevents?startDateTime={Quoted($"{date}T00:00:00.000Z")}&endDateTime={Quoted($"{date}T23:59:59.999Z")}"
            + $"&$filter={Uri.EscapeDataString(RouteAllowlist.ViewReportFilter)}";

        for (var page = 1; next is not null; page++)
        {
            if (page > MaxActivityPages) throw new RequestFailedException($"The activity log of {date} has more than {MaxActivityPages} pages.");

            using var document = await SendPowerBiAsync(HttpMethod.Get, next, null, cancellationToken);
            var root = document.RootElement;
            foreach (var item in Array(root, "activityEventEntities"))
            {
                if (!string.Equals(Text(item, "Activity"), "ViewReport", StringComparison.OrdinalIgnoreCase)) continue;
                if (Id(item, "WorkspaceId") is not { } workspaceId || !wanted.Contains(workspaceId) || Id(item, "ReportId") is not { } reportId) continue;

                var entry = counts.TryGetValue(reportId, out var found) ? found : (workspaceId, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                var person = Text(item, "UserKey") ?? Text(item, "UserId");
                if (!string.IsNullOrEmpty(person)) entry.Item3.Add(person);
                counts[reportId] = (entry.Item1, entry.Item2 + 1, entry.Item3);
            }

            next = NextActivityPage(root);
        }

        return [.. counts.Select(x => new ReportViews(x.Key, x.Value.WorkspaceId, x.Value.Views, Math.Max(1, x.Value.People.Count)))];
    }

    public async Task<IReadOnlyList<SubscriptionInfo>> GetSubscriptionsAsync(Guid personId, CancellationToken cancellationToken)
    {
        var result = new List<SubscriptionInfo>();
        string? continuation = null;
        for (var page = 1; ; page++)
        {
            if (page > MaxSubscriptionPages) throw new RequestFailedException($"One person's subscriptions run to more than {MaxSubscriptionPages} pages.");

            var path = $"admin/users/{personId:D}/subscriptions" + (continuation is null ? "" : $"?continuationToken={Uri.EscapeDataString(continuation)}");
            using var document = await SendPowerBiAsync(HttpMethod.Get, path, null, cancellationToken);
            var root = document.RootElement;

            // Who receives a subscription is not read: only what it sends, how often, and until when.
            foreach (var item in Array(root, "subscriptionEntities"))
            {
                if (Id(item, "id") is not { } id || Id(item, "artifactId") is not { } artifactId) continue;
                result.Add(new SubscriptionInfo(
                    id, personId, artifactId, Text(item, "title") ?? Text(item, "artifactDisplayName") ?? "",
                    item.TryGetProperty("isEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.True,
                    Text(item, "frequency"), Text(item, "attachmentFormat"), Time(item, "startDate"), Time(item, "endDate")));
            }

            continuation = Text(root, "continuationToken");
            if (string.IsNullOrEmpty(continuation)) return result;
        }
    }

    /// <summary>Pages of one person's subscriptions read at most.</summary>
    internal const int MaxSubscriptionPages = 20;

    public async Task<byte[]> GetReportDefinitionAsync(Guid workspaceId, Guid reportId, CancellationToken cancellationToken)
    {
        if (!_scope.AllowsWorkspace(workspaceId)) throw new ReportFileUnavailableException("That workspace is outside the connection's scope.");

        var token = await _credential.GetTokenAsync(new TokenRequestContext([PowerBiScope]), cancellationToken);
        using var request = new HttpRequestMessage(
            HttpMethod.Get, new Uri($"https://{RouteAllowlist.PowerBiHost}/v1.0/myorg/groups/{workspaceId:D}/reports/{reportId:D}/Export"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReportFileUnavailableException((int)response.StatusCode switch
            {
                401 or 403 => $"Power BI refused to hand out the file ({(int)response.StatusCode}). The signed-in identity needs access to the customer's workspace. Upload the file instead.",
                404 => "Power BI has no such report any more. Import again.",
                var status => $"Power BI answered {status}. Try again, or upload the file instead.",
            });
        }

        // A definition is a few hundred kilobytes. Anything far larger is not one, and is not read to its end.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxDefinitionBytes) throw new ReportFileUnavailableException("Power BI handed back something far larger than a report definition, so nothing was kept.");
            buffer.Write(chunk, 0, read);
        }

        var content = buffer.ToArray();
        // Only a definition is kept. A Power BI file can carry a customer's data, and is dropped here unseen.
        return ReleaseFile.Inspect("report.rdl", content).Kind == Core.Catalog.CatalogKind.PaginatedReport
            ? content
            : throw new ReportFileUnavailableException("Power BI did not hand back a paginated report definition, so nothing was kept.");
    }

    internal const int MaxDefinitionBytes = 50 * 1024 * 1024;

    /// <summary>
    /// Where the next page of the activity log is, relative to the Power BI API. Microsoft's own address for it may name
    /// a regional host; only its query is taken, so the request still goes to the one host on the allow-list.
    /// </summary>
    internal static string? NextActivityPage(JsonElement root)
    {
        // Microsoft may hand a token with the last page too; this flag, where it is given, says there is nothing after it.
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("lastResultSet", out var last) && last.ValueKind == JsonValueKind.True) return null;

        if (Text(root, "continuationUri") is { Length: > 0 } uri && Uri.TryCreate(uri, UriKind.Absolute, out var address)
            && address.AbsolutePath.EndsWith("/admin/activityevents", StringComparison.OrdinalIgnoreCase) && address.Query.Length > 1)
        {
            return $"admin/activityevents{address.Query}";
        }

        return Text(root, "continuationToken") is { Length: > 0 } token
            ? $"admin/activityevents?continuationToken={Uri.EscapeDataString($"'{token}'")}"
            : null;
    }

    /// <summary>Pages of the activity log read for one day at most. A day's log is read again from its start next time.</summary>
    internal const int MaxActivityPages = 60;

    /// <summary>How long to wait between asking whether a scan is done.</summary>
    internal static TimeSpan ScanPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    internal const int RefreshablesPageSize = 5000;

    /// <summary>Sends one Power BI request that the SDK has no convenient call for. It still goes through the guard.</summary>
    private async Task<JsonDocument> SendPowerBiAsync(HttpMethod method, string relative, string? body, CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([PowerBiScope]), cancellationToken);
        using var request = new HttpRequestMessage(method, new Uri($"https://{RouteAllowlist.PowerBiHost}/v1.0/myorg/{relative}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new RequestFailedException((int)response.StatusCode, response.ReasonPhrase ?? "");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    /// <summary>Reads a Fabric list to its end, one item at a time.</summary>
    private async IAsyncEnumerable<JsonElement> FabricListAsync(string resource, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([FabricScope]), cancellationToken);
        string? continuation = null;

        do
        {
            var address = new Uri(FabricBase, continuation is null ? resource : $"{resource}?continuationToken={Uri.EscapeDataString(continuation)}");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new RequestFailedException((int)response.StatusCode, response.ReasonPhrase ?? "");

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            foreach (var item in Array(document.RootElement, "value")) yield return item.Clone();
            continuation = Text(document.RootElement, "continuationToken");
        }
        while (!string.IsNullOrEmpty(continuation));
    }

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static JsonElement Object(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Guid? Id(JsonElement element, string name) => Guid.TryParse(Text(element, name), out var id) ? id : null;

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        DateTimeOffset.TryParse(Text(element, name), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    /// <summary>Microsoft's admin API matches capacity IDs as upper-case text.</summary>
    private static string CapacityFilter(Guid capacityId, bool activeOnly) =>
        $"capacityId eq '{capacityId.ToString("D").ToUpperInvariant()}'" + (activeOnly ? " and state eq 'Active'" : "");

    private static WorkspaceInfo ToWorkspace(AdminGroup group, Guid capacityId, bool accessKnown)
    {
        var models = (group.Datasets ?? [])
            .Where(x => Guid.TryParse(x.Id, out _))
            .Select(x => new SemanticModelInfo(Guid.Parse(x.Id), x.Name ?? "", x.IsRefreshable ?? false, x.CreatedDate))
            .ToList();
        var modelIds = models.Select(x => x.Id).ToHashSet();

        var reports = (group.Reports ?? []).Select(x =>
        {
            var paginated = x.ReportType == AdminReportBasePropertiesReportType.PaginatedReport;
            // A report can point at a model in another workspace; only a model in this one is kept as a link.
            Guid? modelId = !paginated && Guid.TryParse(x.DatasetId, out var id) && modelIds.Contains(id) ? id : null;
            return new ReportInfo(x.Id, x.Name ?? "", paginated ? ReportKind.Paginated : ReportKind.PowerBi, modelId, x.ModifiedDateTime);
        }).ToList();

        var access = (group.Users ?? []).Select(x => Access(
            x.Identifier, x.GraphId, x.DisplayName, x.EmailAddress, x.PrincipalType.ToString(), x.GroupUserAccessRight.ToString())).ToList();

        return new WorkspaceInfo(group.Id, capacityId, group.Name ?? "", group.State ?? "", reports, models, access, accessKnown);
    }

    /// <summary>Reads a Fabric list to its end and counts the items. The items themselves are not kept.</summary>
    private async Task<int> CountFabricAsync(string resource, CancellationToken cancellationToken)
    {
        var count = 0;
        await foreach (var _ in FabricListAsync(resource, cancellationToken)) count++;
        return count;
    }

    /// <summary>Runs one check and turns any failure into a sentence an operator can act on. Never throws.</summary>
    private static async Task<CapabilityResult> Try(string key, Func<Task<string>> check)
    {
        try
        {
            return new CapabilityResult(key, CapabilityStatus.Ok, await check());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new CapabilityResult(key, CapabilityStatus.Failed, Explain(key, exception));
        }
    }

    private static string Explain(string key, Exception exception) => exception switch
    {
        RequestFailedException { Status: 401 } => "Microsoft did not accept the sign-in (401). Sign in again and retry.",
        RequestFailedException { Status: 403 } when key == Capability.Inventory =>
            "Microsoft refused the admin API (403). The identity needs the Fabric administrator role, or for a service principal the tenant setting that allows read-only admin APIs.",
        RequestFailedException { Status: 403 } => "Microsoft refused this request (403). The identity lacks the permission for it.",
        RequestFailedException { Status: 429 } => "Microsoft is limiting requests right now (429). Try again in a few minutes.",
        RequestFailedException { Status: > 0 } failed => $"Microsoft answered {failed.Status}.",
        RateBudgetExceededException budget => budget.Message,
        RequestRefusedException refused => $"PBI-Ops refused to send this request: {refused.Reason}",
        Azure.Identity.CredentialUnavailableException =>
            "No sign-in is available. For the Azure CLI, run 'az login' on the machine that runs the server. For a managed identity, check that the server runs where one is assigned.",
        Azure.Identity.AuthenticationFailedException =>
            "The sign-in failed. For the Azure CLI, run 'az login' again. For a service principal, check the tenant ID, the client ID and that the secret has not expired.",
        HttpRequestException or TaskCanceledException => "Microsoft could not be reached. Check the network, then try again.",
        _ => "The check failed unexpectedly. The server log has the details.",
    };
}
