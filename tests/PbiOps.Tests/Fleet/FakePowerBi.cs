using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using PbiOps.Core.Fleet;
using PbiOps.Simulator;

namespace PbiOps.Tests.Fleet;

/// <summary>
/// Stands in for Microsoft's network: it answers the few routes PBI-Ops may
/// call, in Microsoft's JSON shapes, from the invented demo fleet. It sits
/// below the real guard, so anything that reaches it was allowed.
/// </summary>
internal sealed partial class FakePowerBi : HttpMessageHandler
{
    public const string Token = "fake-token-never-stored";

    /// <summary>A slice of the demo fleet, small enough to read many times in a test run.</summary>
    public static readonly IReadOnlyDictionary<Guid, List<WorkspaceInfo>> Estate = new Dictionary<Guid, List<WorkspaceInfo>>
    {
        [DemoFleet.Production.Id] = [.. DemoFleet.Workspaces(DemoFleet.Production.Id).Take(150)],
        [DemoFleet.Uat.Id] = [.. DemoFleet.Workspaces(DemoFleet.Uat.Id)],
    };

    public List<(string Method, string PathAndQuery)> Calls { get; } = [];

    /// <summary>What the identity may do with every capacity, in Power BI's words: Admin, Assign or None.</summary>
    public string CapacityRight { get; set; } = "Admin";

    /// <summary>
    /// How the workspace list treats users. "Listed": as Microsoft does today. "Empty": the field is there and holds nobody,
    /// as Microsoft says it will be. "Refused": asking for it is an error.
    /// </summary>
    public string UsersWithWorkspaces { get; set; } = "Listed";

    /// <summary>False for a scan that says nothing about who has access, whatever it was asked.</summary>
    public bool UsersInScan { get; set; } = true;

    /// <summary>Make a path answer with an error, to test how failures are explained.</summary>
    public Dictionary<string, HttpStatusCode> Failures { get; } = [];

    [GeneratedRegex("capacityId eq '(?<id>[0-9A-Fa-f-]{36})'")]
    private static partial Regex CapacityFilter();

    /// <summary>Everything the tenant's gateways hold, including another team's, as Microsoft would list it.</summary>
    public static readonly List<DataConnectionInfo> AllConnections =
    [
        .. DemoFleet.Connections(DemoFleet.Production.Id), .. DemoFleet.Connections(DemoFleet.Uat.Id), .. DemoFleet.UnrelatedConnections(),
    ];

    private readonly Dictionary<Guid, (List<Guid> Workspaces, bool Users)> _scans = [];

    public List<string> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
        return Answer(request, Bodies.LastOrDefault());
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, string? requestBody)
    {
        var uri = request.RequestUri!;
        Calls.Add((request.Method.Method, Uri.UnescapeDataString(uri.PathAndQuery)));

        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: Token })
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (Failures.FirstOrDefault(x => path.EndsWith(x.Key)) is { Key: not null } failure)
        {
            return new HttpResponseMessage(failure.Value);
        }

        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('=', 2)).ToDictionary(x => Uri.UnescapeDataString(x[0]), x => Uri.UnescapeDataString(x[1].Replace('+', ' ')));

        // A report's file, as Power BI hands it out: a paginated report's definition, or a Power BI file, which is a ZIP.
        if (request.Method == HttpMethod.Get && path.StartsWith("/v1.0/myorg/groups/") && path.EndsWith("/export"))
        {
            var reportId = Guid.Parse(path.Split('/')[^2]);
            var report = Estate.Values.SelectMany(x => x).SelectMany(x => x.Reports).FirstOrDefault(x => x.Id == reportId);
            if (report is null) return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            byte[] file = report.Kind == ReportKind.Paginated ? DemoFleet.Definition(report.Name) : [(byte)'P', (byte)'K', 3, 4, 20, 0, 0, 0];
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(file) };
        }

        if (path == "/v1.0/myorg/admin/groups" && UsersWithWorkspaces == "Refused" && query.GetValueOrDefault("$expand", "").Split(',').Contains("users"))
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = request };
        }

        object body = path switch
        {
            "/v1.0/myorg/capacities" => new
            {
                value = new[] { DemoFleet.Production, DemoFleet.Uat }.Select(x => new
                {
                    id = x.Id.ToString().ToUpperInvariant(), displayName = x.Name, sku = x.Sku, state = x.State, region = x.Region,
                    capacityUserAccessRight = CapacityRight, admins = Array.Empty<string>(),
                }),
            },
            "/v1.0/myorg/admin/groups" => Groups(query),
            "/v1/gateways" => new { value = DemoFleet.Gateways.Select(x => new { id = x.Id, displayName = x.Name, type = x.Type }) },
            "/v1/connections" => Connections(query),
            "/v1.0/myorg/admin/activityevents" => Activity(query),
            _ when path.StartsWith("/v1.0/myorg/admin/users/") && path.EndsWith("/subscriptions") => Subscriptions(Guid.Parse(path.Split('/')[^2]), query),
            "/v1.0/myorg/admin/workspaces/getinfo" => StartScan(requestBody!, query.GetValueOrDefault("getArtifactUsers") == "true"),
            _ when path.StartsWith("/v1.0/myorg/admin/workspaces/scanstatus/") => new { id = path.Split('/')[^1], status = "Succeeded" },
            _ when path.StartsWith("/v1.0/myorg/admin/workspaces/scanresult/") => ScanResult(Guid.Parse(path.Split('/')[^1])),
            _ when path.EndsWith("/refreshables") => new
            {
                value = DemoFleet.RefreshStates(Guid.Parse(path.Split('/')[^2])).Select(x => new
                {
                    id = x.SemanticModelId, kind = "Dataset",
                    lastRefresh = new { status = x.LastStatus, startTime = x.LastStartedAt, endTime = x.LastEndedAt },
                    refreshSchedule = new { enabled = x.ScheduleEnabled },
                }),
            },
            _ => throw new InvalidOperationException($"The fake does not know {request.Method} {uri.AbsolutePath}; the guard should not have let it through."),
        };

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            Headers = { { "RequestId", Guid.NewGuid().ToString() } },
        };
    }

    /// <summary>
    /// The subscriptions one person owns, as Microsoft lists them: in two pages, with dates written the way its samples write
    /// them, with who receives each, which the reader must not keep, and one on a dashboard, which is no report.
    /// </summary>
    private static object Subscriptions(Guid personId, Dictionary<string, string> query)
    {
        var all = DemoFleet.Subscriptions([.. Estate.Values.SelectMany(x => x)], personId).ToList();
        static string? Date(DateTimeOffset? at) => at?.UtcDateTime.ToString("M/d/yyyy h:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture);
        static object Entity(SubscriptionInfo x, string type = "Report") => new
        {
            id = x.Id, title = x.Title, artifactId = x.ArtifactId, artifactDisplayName = x.Title, subArtifactDisplayName = (string?)null,
            artifactType = type, isEnabled = x.Enabled, frequency = x.Frequency, startDate = Date(x.StartsAt), endDate = Date(x.EndsAt),
            linkToContent = true, previewImage = false, attachmentFormat = x.AttachmentFormat,
            users = new[] { new { emailAddress = "reader@example.test", displayName = "A Reader", principalType = "User" } },
        };

        if (query.GetValueOrDefault("continuationToken") == "page-2")
        {
            return new { subscriptionEntities = all.Skip(all.Count / 2).Select(x => Entity(x)) };
        }

        var first = all.Take(all.Count / 2).Select(x => Entity(x)).ToList();
        if (all.Count > 0)
        {
            first.Add(Entity(new SubscriptionInfo(DashboardSubscription, personId, Guid.Parse("dddddddd-0000-0000-0000-000000000001"),
                "Morning dashboard", true, "Daily", null, null, null), "Dashboard"));
        }

        return all.Count == 0
            ? new { subscriptionEntities = Array.Empty<object>() }
            : new
            {
                subscriptionEntities = first.ToArray(),
                continuationUri = $"https://api.powerbi.com/v1.0/myorg/admin/users/{personId}/subscriptions?continuationToken=page-2",
                continuationToken = "page-2",
            };
    }

    /// <summary>A subscription to a dashboard, which PBI-Ops does not import.</summary>
    public static readonly Guid DashboardSubscription = Guid.Parse("dddddddd-0000-0000-0000-000000000002");

    /// <summary>A workspace in the tenant that is none of this installation's business.</summary>
    public static readonly Guid ElsewhereWorkspace = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");

    /// <summary>
    /// One day of the activity log: every opening of a report in the fake estate as the demo fleet counts it, with
    /// events the reader must drop: another workspace's, and activities other than opening a report. Two pages: the
    /// first points at its sequel on a regional host, as Microsoft does; the last says it is the last and still carries a token.
    /// </summary>
    private static object Activity(Dictionary<string, string> query)
    {
        var second = query.TryGetValue("continuationToken", out var token);
        var day = DateOnly.ParseExact((second ? token!.Trim('\'').Split('|')[1] : query["startDateTime"].Trim('\'')[..10]), "yyyy-MM-dd");

        var events = new List<object>();
        foreach (var workspace in Estate.Values.SelectMany(x => x))
        {
            foreach (var view in DemoFleet.Views(workspace, day))
            {
                for (var i = 0; i < view.Views; i++)
                {
                    var person = i % view.Viewers;
                    events.Add(new
                    {
                        Id = Guid.NewGuid(), Activity = "ViewReport", WorkspaceId = view.WorkspaceId, ReportId = view.ReportId,
                        UserKey = $"key-{view.ReportId:N}-{person}", UserId = $"person{person}@example.com", ClientIP = "203.0.113.7",
                    });
                }
            }
        }

        var some = Estate[DemoFleet.Uat.Id][0];
        events.Add(new { Id = Guid.NewGuid(), Activity = "ViewReport", WorkspaceId = ElsewhereWorkspace, ReportId = Guid.NewGuid(), UserKey = "elsewhere", UserId = "x@example.com" });
        events.Add(new { Id = Guid.NewGuid(), Activity = "ExportReport", WorkspaceId = some.Id, ReportId = some.Reports[0].Id, UserKey = "exporter", UserId = "y@example.com" });
        events.Add(new { Id = Guid.NewGuid(), Activity = "ViewDashboard", WorkspaceId = some.Id, UserKey = "dashboards", UserId = "z@example.com" });

        var half = events.Count / 2;
        return second
            ? new { activityEventEntities = events.Skip(half), continuationToken = "there-is-nothing-after-this", lastResultSet = true }
            : new
            {
                activityEventEntities = events.Take(half),
                continuationUri = $"https://wabi-west-europe-redirect.analysis.windows.net/v1.0/myorg/admin/activityevents?continuationToken='{Uri.EscapeDataString($"page-2|{day:yyyy-MM-dd}")}'",
                continuationToken = Uri.EscapeDataString($"page-2|{day:yyyy-MM-dd}"),
                lastResultSet = false,
            };
    }

    /// <summary>Two pages, to exercise paging.</summary>
    private static object Connections(Dictionary<string, string> query)
    {
        var half = AllConnections.Count / 2;
        var page = query.ContainsKey("continuationToken") ? AllConnections.Skip(half) : AllConnections.Take(half);
        return new
        {
            value = page.Select(x => new
            {
                id = x.Id, displayName = x.Name, gatewayId = x.GatewayId, connectivityType = x.ConnectivityType,
                connectionDetails = new { type = x.Type, path = x.Path },
                credentialDetails = new { credentialType = x.CredentialType },
            }),
            continuationToken = query.ContainsKey("continuationToken") ? null : "page-2",
        };
    }

    private object StartScan(string requestBody, bool users)
    {
        using var document = JsonDocument.Parse(requestBody);
        var id = Guid.NewGuid();
        _scans[id] = ([.. document.RootElement.GetProperty("workspaces").EnumerateArray().Select(x => Guid.Parse(x.GetString()!))], users);
        return new { id, status = "NotStarted" };
    }

    private object ScanResult(Guid scanId)
    {
        var asked = _scans[scanId].Workspaces.ToHashSet();
        // Users are returned only when explicitly asked for, as Microsoft's reference says.
        var users = _scans[scanId].Users && UsersInScan;
        var workspaces = Estate.Values.SelectMany(x => x).Where(x => asked.Contains(x.Id)).ToList();
        var models = workspaces.SelectMany(x => x.SemanticModels).Select(x => x.Id).ToHashSet();
        var usages = new[] { DemoFleet.Production.Id, DemoFleet.Uat.Id }.SelectMany(DemoFleet.ModelDatasources)
            .Where(x => models.Contains(x.SemanticModelId)).ToList();

        return new
        {
            workspaces = workspaces.Select(w => new
            {
                id = w.Id, name = w.Name,
                users = users
                    ? w.Access.Select(a => new { identifier = a.PrincipalId, graphId = a.GraphId?.ToString(), displayName = a.DisplayName, principalType = a.Kind.ToString(), groupUserAccessRight = a.Role })
                    : null,
                datasets = w.SemanticModels.Select(m => new
                {
                    id = m.Id, name = m.Name,
                    datasourceUsages = usages.Where(u => u.SemanticModelId == m.Id).Select(u => new { datasourceInstanceId = u.DatasourceId }),
                    // Who may open the model itself comes along with the same question. PBI-Ops has no use for it.
                    users = users ? new[] { new { identifier = "someone@example.test", datasetUserAccessRight = "Read" } } : null,
                }),
            }),
            datasourceInstances = usages.DistinctBy(x => x.DatasourceId).Select(x => new
            {
                datasourceId = x.DatasourceId, gatewayId = x.GatewayId, datasourceType = x.Type,
                connectionDetails = new { server = x.Server, database = x.Database },
            }),
        };
    }

    private object Groups(Dictionary<string, string> query)
    {
        var capacityId = Guid.Parse(CapacityFilter().Match(query["$filter"]).Groups["id"].Value);
        var expand = query.GetValueOrDefault("$expand", "").Split(',');
        var page = (Estate.GetValueOrDefault(capacityId) ?? [])
            .Skip(int.Parse(query.GetValueOrDefault("$skip", "0")))
            .Take(int.Parse(query["$top"]));

        return new
        {
            value = page.Select(w => new
            {
                id = w.Id, name = w.Name, state = w.State, type = "Workspace", isOnDedicatedCapacity = true,
                capacityId = w.CapacityId.ToString().ToUpperInvariant(),
                reports = expand.Contains("reports")
                    ? w.Reports.Select(r => new
                    {
                        id = r.Id, name = r.Name,
                        reportType = r.Kind == ReportKind.Paginated ? "PaginatedReport" : "PowerBIReport",
                        datasetId = r.SemanticModelId?.ToString(), modifiedDateTime = r.ModifiedAt, format = "PBIRLegacy",
                    })
                    : null,
                datasets = expand.Contains("datasets")
                    ? w.SemanticModels.Select(m => new { id = m.Id.ToString(), name = m.Name, isRefreshable = m.IsRefreshable, createdDate = m.CreatedAt, targetStorageMode = "Abf" })
                    : null,
                users = expand.Contains("users")
                    ? w.Access.Where(_ => UsersWithWorkspaces == "Listed")
                        .Select(a => new { identifier = a.PrincipalId, graphId = a.GraphId?.ToString(), displayName = a.DisplayName, principalType = a.Kind.ToString(), groupUserAccessRight = a.Role })
                    : null,
            }),
        };
    }
}

internal sealed class FakeCredential(bool works = true, string token = FakePowerBi.Token) : TokenCredential
{
    public const string Account = "operator@example.test";
    public static readonly Guid TenantId = Guid.Parse("0f0f0f0f-0000-4000-8000-000000000001");

    /// <summary>A token shaped like Microsoft's, naming an invented account. Its signature is not valid.</summary>
    public static string Jwt { get; } = string.Join('.',
        Base64Url("""{"alg":"none"}"""),
        Base64Url($$"""{"upn":"{{Account}}","tid":"{{TenantId}}"}"""),
        "signature");

    private static string Base64Url(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public List<string> Scopes { get; } = [];

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        Scopes.AddRange(requestContext.Scopes);
        return works
            ? new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1))
            : throw new Azure.Identity.CredentialUnavailableException("Azure CLI not installed");
    }

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetToken(requestContext, cancellationToken));
}
