using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Microsoft.PowerBI.Api;
using Microsoft.PowerBI.Api.Models;
using Microsoft.PowerBI.Api.Models.Credentials;
using PbiOps.Core.Catalog;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Requests;
using PbiOps.PowerBi.Http;

namespace PbiOps.Writes;

/// <summary>
/// Changes a real Power BI estate, through Microsoft's SDK, one operation at a
/// time. Every request passes the receipt and the write guard before it could
/// leave.
///
/// It cannot be built from outside this assembly. Its only constructor is
/// internal and takes the network and the scope as parameters; the one door,
/// <see cref="WriteAssembly"/>, builds it from the permit it is handed.
/// </summary>
public sealed class PowerBiFleetWriter : IFleetWriter, IRightsProbe
{
    private static readonly Uri PowerBiBase = new($"https://{RouteAllowlist.PowerBiHost}");

    private readonly WriteScope _scope;
    private readonly IReleaseStore _releases;
    private readonly TimeProvider _time;
    private readonly HttpClient _http;
    private readonly PowerBIClient _powerBi;

    /// <summary>How long a publish is waited for before the step is reported as still running.</summary>
    internal TimeSpan ImportPatience { get; init; } = TimeSpan.FromMinutes(3);

    /// <param name="network">Where requests go once the guard has let them through. In the product nothing supplies this.</param>
    internal PowerBiFleetWriter(
        TokenCredential credential, WriteScope scope, HttpMessageHandler network, IRequestLedger ledger, IReleaseStore releases, TimeProvider time)
    {
        _scope = scope;
        _releases = releases;
        _time = time;

        // The receipt sits outside the guard, so a refused write is recorded too.
        var guard = new WriteGuard(scope) { InnerHandler = network };
        _http = new HttpClient(new LedgerHandler(ledger, time) { InnerHandler = guard }, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(5) };

        var options = new PowerBIClientOptions { Transport = new HttpClientTransport(_http) };
        // The plan runner decides when to try again; the SDK must not retry on its own.
        options.Retry.MaxRetries = 0;
        options.Diagnostics.IsTelemetryEnabled = false;
        options.Diagnostics.IsLoggingContentEnabled = false;
        options.Diagnostics.IsDistributedTracingEnabled = false;
        _powerBi = new PowerBIClient(credential, PowerBiBase, null, options);
    }

    public void Dispose() => _http.Dispose();

    public async Task<OperationOutcome> ApplyAsync(FleetOperation operation, ConnectionCredential? credential, CancellationToken cancellationToken)
    {
        try
        {
            return operation switch
            {
                CreateWorkspace create => new OperationOutcome(await CreateWorkspaceAsync(create, cancellationToken)),
                DeleteWorkspace delete => await DeleteWorkspaceAsync(delete, cancellationToken),
                GrantAccess grant => await GrantAsync(grant, cancellationToken),
                RevokeAccess revoke => await GoneAsync(() => _powerBi.Groups.DeleteUserInGroupAsync(revoke.Workspace.Value, revoke.PrincipalId, null, cancellationToken)),
                CreateConnection create => new OperationOutcome(await CreateConnectionAsync(create, credential, cancellationToken)),
                DeleteConnection delete => await DeleteConnectionAsync(delete, cancellationToken),
                PublishItem publish => new OperationOutcome(await PublishAsync(publish, cancellationToken)),
                DeleteItem delete => await GoneAsync(() => delete.Kind == CatalogKind.SemanticModel
                    ? _powerBi.Datasets.DeleteDatasetInGroupAsync(delete.WorkspaceId, delete.ItemId.ToString(), cancellationToken)
                    : _powerBi.Reports.DeleteReportInGroupAsync(delete.WorkspaceId, delete.ItemId, cancellationToken)),
                BindToConnection bind => await BindAsync(bind, cancellationToken),
                RefreshModel refresh => await RefreshAsync(refresh, cancellationToken),
                EnableRefreshSchedule enable => await EnableScheduleAsync(enable, cancellationToken),
                _ => throw new ChangeFailedException($"PBI-Ops does not know how to {operation.Action} in Power BI."),
            };
        }
        catch (RequestFailedException failed)
        {
            throw Explain(failed);
        }
        catch (RequestRefusedException refused)
        {
            throw new ChangeFailedException($"PBI-Ops's own guard refused this request: {refused.Reason}");
        }
        catch (HttpRequestException)
        {
            throw new TransientChangeException("Power BI could not be reached.");
        }
    }

    /// <summary>
    /// Asks for a gateway, which Power BI hands over only to an admin of it. A read: nothing is changed.
    /// It passes the receipt and the guard like every other request, so a gateway outside the scope is never asked about.
    /// </summary>
    public async Task<RightAnswer> GatewayAdminAsync(Guid gatewayId, CancellationToken cancellationToken)
    {
        try
        {
            await _powerBi.Gateways.GetGatewayAsync(gatewayId, cancellationToken);
            return new RightAnswer(RightStatus.Ok);
        }
        catch (RequestFailedException failed) when (failed.Status is 401 or 403 or 404)
        {
            var code = string.IsNullOrWhiteSpace(failed.ErrorCode) ? "" : $", {failed.ErrorCode}";
            return new RightAnswer(RightStatus.Missing, failed.Status == 401
                ? "Power BI did not accept the sign-in when asked for this gateway (401)."
                : $"Power BI does not hand this gateway over to it ({failed.Status}{code}).");
        }
        catch (RequestFailedException failed)
        {
            return new RightAnswer(RightStatus.Unknown, failed.Status == 429 ? "Power BI asked to slow down." : $"Power BI did not answer properly ({failed.Status}).");
        }
        catch (RequestRefusedException refused)
        {
            return new RightAnswer(RightStatus.Missing, $"PBI-Ops may not use this gateway: {refused.Reason}");
        }
        catch (HttpRequestException)
        {
            return new RightAnswer(RightStatus.Unknown, "Power BI could not be reached.");
        }
    }

    /* ------------------------------ Workspaces ------------------------------ */

    private async Task<Guid> CreateWorkspaceAsync(CreateWorkspace create, CancellationToken cancellationToken)
    {
        if (!_scope.AllowsCapacity(create.CapacityId)) throw new ChangeFailedException($"Capacity {create.CapacityName} is not in scope.");

        // A workspace of this name may be there already, for example from this plan's own earlier attempt.
        var named = await _powerBi.Groups.GetGroupsAsync($"name eq '{create.WorkspaceName.Replace("'", "''")}'", null, null, cancellationToken);
        var existing = named.Value.Value.FirstOrDefault(x => string.Equals(x.Name, create.WorkspaceName, StringComparison.OrdinalIgnoreCase));

        Guid id;
        if (existing is null)
        {
            id = (await _powerBi.Groups.CreateGroupAsync(new GroupCreationRequest(create.WorkspaceName), true, cancellationToken)).Value.Id;
            // On record before anything else is done with it: if the next request fails, running the step again finds it as ours.
            if (_scope.WorkspaceCreated is { } created) await created(id, create.WorkspaceName, cancellationToken);
        }
        else if (_scope.AllowsWorkspace(existing.Id))
        {
            id = existing.Id;
        }
        else if (_scope.OnlyOwnWorkspaces)
        {
            throw new ChangeFailedException($"A workspace called {create.WorkspaceName} exists already, and PBI-Ops did not create it. It is left alone.");
        }
        else if (existing.CapacityId is null || existing.CapacityId == create.CapacityId)
        {
            id = existing.Id;
        }
        else
        {
            // It sits on a capacity this plan has nothing to do with. It is somebody else's.
            throw new ChangeFailedException($"A workspace called {create.WorkspaceName} exists already on another capacity. It is left alone.");
        }

        _scope.Admit(id);
        if (existing?.CapacityId != create.CapacityId)
        {
            await _powerBi.Groups.AssignToCapacityAsync(id, new AssignToCapacityRequest(create.CapacityId), cancellationToken);
        }

        return id;
    }

    private async Task<OperationOutcome> DeleteWorkspaceAsync(DeleteWorkspace delete, CancellationToken cancellationToken)
    {
        var outcome = await GoneAsync(() => _powerBi.Groups.DeleteGroupAsync(delete.Workspace.Value, cancellationToken));
        if (_scope.WorkspaceDeleted is { } deleted) await deleted(delete.Workspace.Value, cancellationToken);
        return outcome;
    }

    private async Task<OperationOutcome> GrantAsync(GrantAccess grant, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<GroupUserAccessRight>(grant.Role, ignoreCase: true, out var right) || right == GroupUserAccessRight.None)
        {
            throw new ChangeFailedException($"\"{grant.Role}\" is not a workspace role Power BI knows.");
        }

        var user = new GroupUser(grant.PrincipalId, grant.Kind switch
        {
            PrincipalKind.Group => PrincipalType.Group,
            PrincipalKind.App => PrincipalType.App,
            _ => PrincipalType.User,
        }, right);

        try
        {
            await _powerBi.Groups.AddGroupUserAsync(grant.Workspace.Value, user, cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status is 400 or 409)
        {
            // Power BI refuses to add someone who is there already. Make sure the role is the one wanted instead.
            await _powerBi.Groups.UpdateGroupUserAsync(grant.Workspace.Value, user, cancellationToken);
        }

        return new OperationOutcome();
    }

    /* ------------------------------ Connections ------------------------------ */

    private async Task<Guid> CreateConnectionAsync(CreateConnection create, ConnectionCredential? credential, CancellationToken cancellationToken)
    {
        if (create.GatewayId is not { } gatewayId) throw new ChangeFailedException($"Connection {create.ConnectionName} has no gateway to be created on.");
        if (string.IsNullOrWhiteSpace(create.Path) || ConnectionTemplates.Blanks(create.Path).Count > 0)
        {
            throw new ChangeFailedException($"Where connection {create.ConnectionName} points is not complete.");
        }

        var existing = (await _powerBi.Gateways.GetDatasourcesAsync(gatewayId, cancellationToken)).Value.Value
            .FirstOrDefault(x => string.Equals(x.DatasourceName, create.ConnectionName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing.Id;

        if (credential is null)
        {
            throw new ChangeFailedException($"Connection {create.ConnectionName} needs its credential. Continue the plan and supply it.");
        }

        var (type, details) = Describe(create);
        var gateway = (await _powerBi.Gateways.GetGatewayAsync(gatewayId, cancellationToken)).Value;

        // The credential is encrypted with the gateway's own public key before it leaves, so only the gateway can read it.
        var secret = new CredentialDetails(
            new BasicCredentials(credential.Username, credential.Password), CredentialType.Basic, PrivacyOf(create),
            EncryptedConnection.Encrypted, new GatewayCredentialEncryptor(gateway.PublicKey), null);

        return (await _powerBi.Gateways.CreateDatasourceAsync(
            gatewayId, new PublishDatasourceToGatewayRequest(type, details, secret, create.ConnectionName), cancellationToken)).Value.Id;
    }

    /// <summary>The privacy level the plan asks for. Power BI's own default where it asks for none.</summary>
    internal static PrivacyLevel PrivacyOf(CreateConnection create) => create.PrivacyLevel?.ToLowerInvariant() switch
    {
        null or "" or "none" => PrivacyLevel.None,
        "organizational" => PrivacyLevel.Organizational,
        "private" => PrivacyLevel.Private,
        "public" => PrivacyLevel.Public,
        _ => throw new ChangeFailedException($"Connection {create.ConnectionName} asks for a privacy level Power BI does not know: {create.PrivacyLevel}."),
    };

    /// <summary>The type and the connection details in the words Power BI's gateway API uses.</summary>
    internal static (string Type, string Details) Describe(CreateConnection create)
    {
        var path = create.Path!.Trim();
        switch (create.Type.ToLowerInvariant())
        {
            case "odbc":
                return ("ODBC", JsonSerializer.Serialize(new { connectionString = path }));

            case "postgresql" or "sql" or "mysql":
                var parts = path.Split(';', StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || parts.Any(x => x.Length == 0 || x.Contains('=')))
                {
                    throw new ChangeFailedException($"Where connection {create.ConnectionName} points must be a server and a database, as \"server;database\".");
                }

                var type = create.Type.ToLowerInvariant() switch { "postgresql" => "PostgreSql", "sql" => "Sql", _ => "MySql" };
                return (type, JsonSerializer.Serialize(new { server = parts[0], database = parts[1] }));

            default:
                throw new ChangeFailedException($"PBI-Ops does not know how to create a {create.Type} connection. Create it in Power BI.");
        }
    }

    private async Task<OperationOutcome> DeleteConnectionAsync(DeleteConnection delete, CancellationToken cancellationToken)
    {
        if (delete.GatewayId is not { } gatewayId) throw new ChangeFailedException($"It is not known which gateway connection {delete.ConnectionName} is on.");
        return await GoneAsync(() => _powerBi.Gateways.DeleteDatasourceAsync(gatewayId, delete.ConnectionId, cancellationToken));
    }

    /* --------------------------- Reports and models --------------------------- */

    private async Task<Guid> PublishAsync(PublishItem publish, CancellationToken cancellationToken)
    {
        if (await _releases.ReadAsync(publish.ReleaseId, cancellationToken) is not var (release, content))
        {
            throw new ChangeFailedException($"Release {publish.Version} of {publish.ItemName} is no longer there. Upload it again and write the plan again.");
        }

        var workspaceId = publish.Workspace.Value;
        var paginated = publish.Kind == CatalogKind.PaginatedReport;

        // A paginated report can only be overwritten when it exists, and only created when it does not.
        var mode = ImportConflictHandlerMode.CreateOrOverwrite;
        if (paginated)
        {
            var reports = (await _powerBi.Reports.GetReportsInGroupAsync(workspaceId, cancellationToken)).Value.Value;
            mode = reports.Any(x => x.Name == publish.ItemName && string.Equals(x.ReportType?.ToString(), "PaginatedReport", StringComparison.OrdinalIgnoreCase))
                ? ImportConflictHandlerMode.Overwrite
                : ImportConflictHandlerMode.Abort;
        }

        using var file = new MemoryStream(content, writable: false);
        var started = (await _powerBi.Imports.PostImportWithFileAsyncInGroup(
            workspaceId, file, publish.ItemName + Path.GetExtension(release.FileName).ToLowerInvariant(), mode, cancellationToken: cancellationToken)).Value;

        var deadline = _time.GetUtcNow() + ImportPatience;
        var import = started;
        while (import.ImportState is null || import.ImportState == ImportState.Publishing)
        {
            if (_time.GetUtcNow() >= deadline)
            {
                throw new TransientChangeException($"Power BI is still publishing {publish.ItemName}.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), _time, cancellationToken);
            import = (await _powerBi.Imports.GetImportInGroupAsync(workspaceId, started.Id, cancellationToken)).Value;
        }

        if (import.ImportState != ImportState.Succeeded)
        {
            throw new ChangeFailedException($"Power BI could not publish {publish.ItemName}{(import.Error?.Code is { } code ? $" ({code})" : "")}.");
        }

        return import.Reports.FirstOrDefault()?.Id
            ?? throw new ChangeFailedException($"Power BI published {publish.ItemName} but did not say which report it became.");
    }

    private async Task<OperationOutcome> BindAsync(BindToConnection bind, CancellationToken cancellationToken)
    {
        if (bind.GatewayId is not { } gatewayId) throw new ChangeFailedException($"It is not known which gateway connection {bind.ConnectionName} is on.");
        var workspaceId = bind.Workspace.Value;
        var connectionId = bind.Connection.Value;

        if (bind.Kind == CatalogKind.SemanticModel)
        {
            var modelId = bind.ItemId?.ToString()
                ?? (await _powerBi.Datasets.GetDatasetsInGroupAsync(workspaceId, cancellationToken)).Value.Value.FirstOrDefault(x => x.Name == bind.ItemName)?.Id
                ?? throw new ChangeFailedException($"Semantic model {bind.ItemName} is not in {bind.WorkspaceName}.");

            // Only its owner may point a model somewhere, so the identity takes it over first.
            await _powerBi.Datasets.TakeOverInGroupAsync(workspaceId, modelId, cancellationToken);
            var request = new BindToGatewayRequest(gatewayId);
            request.DatasourceObjectIds.Add(connectionId);
            await _powerBi.Datasets.BindToGatewayInGroupAsync(workspaceId, modelId, request, cancellationToken);
            return new OperationOutcome();
        }

        var reportId = bind.ItemId
            ?? (await _powerBi.Reports.GetReportsInGroupAsync(workspaceId, cancellationToken)).Value.Value
                .FirstOrDefault(x => x.Name == bind.ItemName && string.Equals(x.ReportType?.ToString(), "PaginatedReport", StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new ChangeFailedException($"Report {bind.ItemName} is not in {bind.WorkspaceName}.");

        await _powerBi.Reports.TakeOverInGroupAsync(workspaceId, reportId, cancellationToken);
        var sources = (await _powerBi.Reports.GetDatasourcesInGroupAsync(workspaceId, reportId, cancellationToken)).Value.Value
            .Select(x => x.Name).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        if (sources.Count == 0)
        {
            throw new ChangeFailedException($"Power BI lists no named data source for report {bind.ItemName}, so there is nothing to point at the connection.");
        }

        await _powerBi.Reports.BindToGatewayInGroupAsync(
            workspaceId, reportId,
            new RdlBindToGatewayRequest(gatewayId, sources.Select(name => new RdlBindDetail(name) { DataSourceObjectId = connectionId })), cancellationToken);
        return new OperationOutcome();
    }

    private async Task<OperationOutcome> RefreshAsync(RefreshModel refresh, CancellationToken cancellationToken)
    {
        await _powerBi.Datasets.RefreshDatasetInGroupAsync(
            refresh.WorkspaceId, refresh.ModelId.ToString(), new DatasetRefreshRequest(NotifyOption.NoNotification), cancellationToken);
        return new OperationOutcome();
    }

    private async Task<OperationOutcome> EnableScheduleAsync(EnableRefreshSchedule enable, CancellationToken cancellationToken)
    {
        var modelId = enable.ModelId.ToString();
        var current = (await _powerBi.Datasets.GetRefreshScheduleInGroupAsync(enable.WorkspaceId, modelId, cancellationToken)).Value;
        if (current.Enabled == true) return new OperationOutcome();
        if (current.Days.Count == 0 || current.Times.Count == 0)
        {
            throw new ChangeFailedException($"The schedule of {enable.ModelName} has no days or times set, so there is nothing to switch on. Set them in Power BI.");
        }

        // Power BI wants the days and times sent along when a schedule is switched on; they are sent back unchanged.
        var schedule = new RefreshSchedule { Enabled = true, LocalTimeZoneId = current.LocalTimeZoneId };
        foreach (var day in current.Days) schedule.Days.Add(day);
        foreach (var time in current.Times) schedule.Times.Add(time);
        await _powerBi.Datasets.UpdateRefreshScheduleInGroupAsync(enable.WorkspaceId, modelId, new RefreshScheduleRequest(schedule), cancellationToken);
        return new OperationOutcome();
    }

    /* ------------------------------- Plumbing ------------------------------- */

    /// <summary>Makes sure something is gone. Finding it gone already is success: the operation is safe to repeat.</summary>
    private static async Task<OperationOutcome> GoneAsync(Func<Task<Response>> delete)
    {
        try
        {
            await delete();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }

        return new OperationOutcome();
    }

    /// <summary>Turns Power BI's answer into a sentence for the operator. Nothing from the response body is passed on but its error code.</summary>
    private static Exception Explain(RequestFailedException failed)
    {
        var code = string.IsNullOrWhiteSpace(failed.ErrorCode) ? "" : $", {failed.ErrorCode}";
        switch (failed.Status)
        {
            case 429:
                var wait = failed.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var seconds) == true && int.TryParse(seconds, out var parsed)
                    ? TimeSpan.FromSeconds(Math.Clamp(parsed, 1, 24 * 3600))
                    : (TimeSpan?)null;
                return new TransientChangeException("Power BI asked to slow down.", wait);

            case 408 or >= 500:
                return new TransientChangeException($"Power BI did not answer properly ({failed.Status}).");

            case 401:
                return new ChangeFailedException("Power BI did not accept the sign-in (401).");

            case 403:
                return new ChangeFailedException($"The identity PBI-Ops uses is not allowed to do this (403{code}).");

            case 404:
                return new ChangeFailedException($"Power BI could not find what this step acts on (404{code}).");

            default:
                return new ChangeFailedException($"Power BI refused this ({failed.Status}{code}).");
        }
    }
}
