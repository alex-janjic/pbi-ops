using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PbiOps.Tests.Writes;

/// <summary>
/// Stands in for Power BI on the far side of the write guard. It keeps a small
/// estate in memory and answers the write routes in Microsoft's JSON shapes,
/// so the writer is tested through Microsoft's own SDK. Anything that reaches
/// it was let through by the guard.
/// </summary>
internal sealed partial class FakeTenant : HttpMessageHandler
{
    public const string Token = "fake-token-never-stored";

    /// <summary>The token this tenant takes. A test that signs in with another one says so here.</summary>
    public string AcceptedToken { get; init; } = Token;

    internal sealed record Workspace(Guid Id, string Name)
    {
        public Guid? CapacityId { get; set; }

        public Dictionary<string, (string Role, string Type)> Users { get; } = [];

        public Dictionary<Guid, (string Name, string Type, string? DatasetId)> Reports { get; } = [];

        public Dictionary<Guid, string> Datasets { get; } = [];
    }

    internal sealed record Datasource(Guid Id, Guid GatewayId, string Name, string Type, string ConnectionDetails);

    private readonly RSA _gatewayKey = RSA.Create(2048);

    /// <summary>
    /// Does what a gateway does with a credential it is sent: opens it with its private key. The steps are
    /// the reverse of Microsoft's scheme for keys above 1024 bits, written here independently of the product's code.
    /// </summary>
    public string ReadCredential(string credentials)
    {
        // The RSA part is 256 bytes, which is 344 characters of base64; the sealed message follows.
        var keys = _gatewayKey.Decrypt(Convert.FromBase64String(credentials[..344]), RSAEncryptionPadding.OaepSHA256);
        var message = Convert.FromBase64String(credentials[344..]);
        (keys.Length, keys[0], keys[1], message[0], message[1]).ShouldBe((2 + 32 + 64, (byte)0, (byte)1, (byte)0, (byte)0));
        var (encryptionKey, macKey) = (keys[2..34], keys[34..]);
        var (tag, iv, cipher) = (message[2..34], message[34..50], message[50..]);

        CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(macKey, (byte[])[0, 0, .. iv, .. cipher]), tag).ShouldBeTrue("the message was not signed with the key sent");
        using var aes = Aes.Create();
        aes.Key = encryptionKey;
        return Encoding.UTF8.GetString(aes.DecryptCbc(cipher, iv, PaddingMode.PKCS7));
    }

    public Dictionary<Guid, Workspace> Workspaces { get; } = [];

    public List<Datasource> Datasources { get; } = [];

    public Dictionary<string, JsonObject> Schedules { get; } = [];

    public List<(string Method, string Path)> Calls { get; } = [];

    /// <summary>The JSON bodies received, by "METHOD path".</summary>
    public List<(string Route, JsonNode Body)> Bodies { get; } = [];

    public List<(string DisplayName, string NameConflict, int Bytes)> Imports { get; } = [];

    public List<(string DatasetId, Guid Gateway, List<Guid> Datasources)> ModelBindings { get; } = [];

    public List<(Guid ReportId, Guid Gateway, List<(string Name, Guid Datasource)> Details)> ReportBindings { get; } = [];

    public List<string> Refreshed { get; } = [];

    public List<(Guid ReportId, JsonNode Body)> TokenRequests { get; } = [];

    public List<(Guid ReportId, JsonNode Body)> ExportRequests { get; } = [];

    /// <summary>An export ID as Microsoft makes them: not a GUID, and with characters that have to be encoded in an address.</summary>
    public string ExportId { get; set; } = "Mi9C/5419i+PS4=";

    public int ExportPolls { get; set; } = 1;

    public List<string> TakenOver { get; } = [];

    /// <summary>Make the next requests whose "METHOD path" matches answer with a status instead.</summary>
    public List<(Regex Route, HttpStatusCode Status, string? Body, int? RetryAfter)> Failures { get; } = [];

    /// <summary>How many times an import says "still publishing" before it finishes.</summary>
    public int PublishingPolls { get; set; } = 1;

    public string ImportOutcome { get; set; } = "Succeeded";

    private readonly Dictionary<Guid, (Guid Workspace, int Polls, Guid ReportId, string? DatasetId)> _imports = [];

    public Workspace Add(Workspace workspace)
    {
        Workspaces[workspace.Id] = workspace;
        return workspace;
    }

    public void FailNext(string route, HttpStatusCode status, string? body = null, int? retryAfter = null) =>
        Failures.Add((new Regex(route), status, body, retryAfter));

    [GeneratedRegex("^/v1\\.0/myorg/(?<rest>.*)$")]
    private static partial Regex Prefix();

    [GeneratedRegex("name eq '(?<name>(?:[^']|'')*)'")]
    private static partial Regex NameFilter();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        Calls.Add((request.Method.Method, path));

        if (request.Headers.Authorization is not { Scheme: "Bearer" } sent || sent.Parameter != AcceptedToken) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (uri.Host != "api.powerbi.com" || !Prefix().IsMatch(path)) return new HttpResponseMessage(HttpStatusCode.NotFound);

        var route = $"{request.Method.Method} {path}";
        for (var i = 0; i < Failures.Count; i++)
        {
            if (!Failures[i].Route.IsMatch(route)) continue;
            var failure = Failures[i];
            Failures.RemoveAt(i);
            var failed = new HttpResponseMessage(failure.Status);
            if (failure.Body is not null) failed.Content = new StringContent(failure.Body, Encoding.UTF8, "application/json");
            if (failure.RetryAfter is { } seconds) failed.Headers.TryAddWithoutValidation("Retry-After", seconds.ToString());
            return failed;
        }

        JsonNode? body = null;
        var bytes = 0;
        if (request.Content is not null)
        {
            var raw = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            bytes = raw.Length;
            if (request.Content.Headers.ContentType?.MediaType == "application/json" && raw.Length > 0)
            {
                body = JsonNode.Parse(raw);
                Bodies.Add((route, body!));
            }
        }

        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('=', 2)).ToDictionary(x => Uri.UnescapeDataString(x[0]), x => Uri.UnescapeDataString(x.ElementAtOrDefault(1) ?? ""));
        // Split first and decode after, as a server does: an encoded slash inside an ID is part of the ID.
        var parts = Prefix().Match(uri.AbsolutePath).Groups["rest"].Value.Split('/').Select(Uri.UnescapeDataString).ToArray();
        return Answer(request.Method.Method, parts, query, body, bytes);
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK);

    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    private static object Group(Workspace x) => new { id = x.Id, name = x.Name, isOnDedicatedCapacity = x.CapacityId is not null, capacityId = x.CapacityId };

    private HttpResponseMessage Answer(string method, string[] parts, Dictionary<string, string> query, JsonNode? body, int bytes)
    {
        switch (parts)
        {
            case ["groups"] when method == "GET":
                var wanted = NameFilter().Match(query.GetValueOrDefault("$filter", "")) is { Success: true } match ? match.Groups["name"].Value.Replace("''", "'") : null;
                return Json(new { value = Workspaces.Values.Where(x => wanted is null || x.Name == wanted).Select(Group) });

            case ["groups"] when method == "POST":
                var created = Add(new Workspace(Guid.NewGuid(), (string)body!["name"]!));
                return Json(Group(created));

            case ["gateways", var gateway] when method == "GET":
                var key = _gatewayKey.ExportParameters(false);
                return Json(new
                {
                    id = gateway, name = "fake-gateway", type = "Resource",
                    publicKey = new { exponent = Convert.ToBase64String(key.Exponent!), modulus = Convert.ToBase64String(key.Modulus!) },
                });

            case ["gateways", var gateway, "datasources"] when method == "GET":
                return Json(new { value = Datasources.Where(x => x.GatewayId == Guid.Parse(gateway)).Select(Source) });

            case ["gateways", var gateway, "datasources"] when method == "POST":
                var source = new Datasource(
                    Guid.NewGuid(), Guid.Parse(gateway), (string)body!["dataSourceName"]!, (string)body["dataSourceType"]!, (string)body["connectionDetails"]!);
                Datasources.Add(source);
                return Json(Source(source), HttpStatusCode.Created);

            case ["gateways", _, "datasources", var id] when method == "DELETE":
                return Datasources.RemoveAll(x => x.Id == Guid.Parse(id)) > 0 ? Ok() : NotFound();
        }

        if (parts is not ["groups", var workspaceId, ..] || !Workspaces.TryGetValue(Guid.Parse(workspaceId), out var workspace)) return NotFound();

        switch (parts[2..])
        {
            case [] when method == "DELETE":
                Workspaces.Remove(workspace.Id);
                return Ok();

            case ["AssignToCapacity"] when method == "POST":
                workspace.CapacityId = (Guid)body!["capacityId"]!;
                return Ok();

            case ["users"] when method is "POST" or "PUT":
                var identifier = (string)body!["identifier"]!;
                if (method == "POST" && workspace.Users.ContainsKey(identifier))
                {
                    return Json(new { error = new { code = "AddingAlreadyExistsGroupUserNotSupportedError", message = "secret text from the service" } }, HttpStatusCode.BadRequest);
                }

                if (method == "PUT" && !workspace.Users.ContainsKey(identifier)) return NotFound();
                workspace.Users[identifier] = ((string)body["groupUserAccessRight"]!, (string)body["principalType"]!);
                return Ok();

            case ["users", var user] when method == "DELETE":
                return workspace.Users.Remove(user) ? Ok() : NotFound();

            case ["reports"] when method == "GET":
                return Json(new { value = workspace.Reports.Select(x => new { id = x.Key, name = x.Value.Name, reportType = x.Value.Type, datasetId = x.Value.DatasetId }) });

            case ["datasets"] when method == "GET":
                return Json(new { value = workspace.Datasets.Select(x => new { id = x.Key.ToString(), name = x.Value }) });

            case ["imports"] when method == "POST":
                var display = query["datasetDisplayName"];
                var name = Path.GetFileNameWithoutExtension(display);
                var paginated = display.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase);
                var type = paginated ? "PaginatedReport" : "PowerBIReport";
                var existing = workspace.Reports.FirstOrDefault(x => x.Value.Name == name && x.Value.Type == type);
                var conflict = query.GetValueOrDefault("nameConflict", "Ignore");
                if (paginated && conflict == "Overwrite" && existing.Value.Name is null) return Json(new { error = new { code = "ReportNotFound" } }, HttpStatusCode.BadRequest);
                if (paginated && conflict == "Abort" && existing.Value.Name is not null) return Json(new { error = new { code = "DuplicateReportName" } }, HttpStatusCode.Conflict);

                Imports.Add((display, conflict, bytes));
                var reportId = existing.Value.Name is null ? Guid.NewGuid() : existing.Key;
                var datasetId = paginated ? null : existing.Value.DatasetId ?? Guid.NewGuid().ToString();
                var importId = Guid.NewGuid();
                _imports[importId] = (workspace.Id, PublishingPolls, reportId, datasetId);
                return Json(new { id = importId, importState = "Publishing" }, HttpStatusCode.Accepted);

            case ["imports", var import] when method == "GET":
                if (!_imports.TryGetValue(Guid.Parse(import), out var running)) return NotFound();
                if (running.Polls > 0)
                {
                    _imports[Guid.Parse(import)] = running with { Polls = running.Polls - 1 };
                    return Json(new { id = import, importState = "Publishing" });
                }

                if (ImportOutcome != "Succeeded") return Json(new { id = import, importState = "Failed", error = new { code = "RequestedFileIsEncryptedOrCorrupted" } });
                var done = Imports[^1];
                var reportName = Path.GetFileNameWithoutExtension(done.DisplayName);
                workspace.Reports[running.ReportId] = (reportName, running.DatasetId is null ? "PaginatedReport" : "PowerBIReport", running.DatasetId);
                if (running.DatasetId is not null) workspace.Datasets[Guid.Parse(running.DatasetId)] = reportName;
                return Json(new
                {
                    id = import, importState = "Succeeded",
                    reports = new[] { new { id = running.ReportId, name = reportName } },
                    datasets = running.DatasetId is null ? [] : new[] { new { id = running.DatasetId, name = reportName } },
                });

            case ["reports", var report] when method == "DELETE":
                return workspace.Reports.Remove(Guid.Parse(report)) ? Ok() : NotFound();

            case ["datasets", var dataset] when method == "DELETE":
                return workspace.Datasets.Remove(Guid.Parse(dataset)) ? Ok() : NotFound();

            case [("datasets" or "reports"), var taken, "Default.TakeOver"] when method == "POST":
                TakenOver.Add(taken);
                return Ok();

            case ["datasets", var dataset, "Default.BindToGateway"] when method == "POST":
                ModelBindings.Add((dataset, (Guid)body!["gatewayObjectId"]!, [.. body["datasourceObjectIds"]!.AsArray().Select(x => (Guid)x!)]));
                return Ok();

            case ["reports", var report, "datasources"] when method == "GET":
                return Json(new { value = new[] { new { name = "ReportData", datasourceType = "ODBC" }, new { name = "Lookup", datasourceType = "ODBC" } } });

            case ["reports", var report, "Default.BindToGateway"] when method == "POST":
                ReportBindings.Add((Guid.Parse(report), (Guid)body!["gatewayObjectId"]!,
                    [.. body["bindDetails"]!.AsArray().Select(x => ((string)x!["dataSourceName"]!, (Guid)x["dataSourceObjectId"]!))]));
                return Ok();

            case ["reports", var report, "GenerateToken"] when method == "POST":
                TokenRequests.Add((Guid.Parse(report), body!));
                return Json(new { token = "H4sI.embed-token-for-" + report, tokenId = Guid.NewGuid(), expiration = "2026-11-22T10:00:00Z" });

            case ["reports", var report, "ExportTo"] when method == "POST":
                ExportRequests.Add((Guid.Parse(report), body!));
                return Json(new { id = ExportId, status = "Running", percentComplete = 0, reportId = report }, HttpStatusCode.Accepted);

            case ["reports", var report, "exports", var export] when method == "GET":
                if (export != ExportId) return NotFound();
                return ExportPolls-- > 0
                    ? Json(new { id = ExportId, status = "Running", percentComplete = 40 }, HttpStatusCode.Accepted)
                    : Json(new { id = ExportId, status = "Succeeded", percentComplete = 100, resourceFileExtension = ".pdf" });

            case ["reports", var report, "exports", var export, "file"] when method == "GET":
                return export == ExportId
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("%PDF-1.7 exported")) }
                    : NotFound();

            case ["datasets", var dataset, "refreshes"] when method == "POST":
                Refreshed.Add(dataset);
                return new HttpResponseMessage(HttpStatusCode.Accepted);

            case ["datasets", var dataset, "refreshSchedule"] when method == "GET":
                return Schedules.TryGetValue(dataset, out var schedule) ? Json(schedule) : NotFound();

            case ["datasets", var dataset, "refreshSchedule"] when method == "PATCH":
                Schedules[dataset] = body!["value"]!.DeepClone().AsObject();
                return Ok();
        }

        return NotFound();
    }

    private static object Source(Datasource x) => new
    {
        id = x.Id, gatewayId = x.GatewayId, datasourceName = x.Name, datasourceType = x.Type, connectionDetails = x.ConnectionDetails, credentialType = "Basic",
    };
}
