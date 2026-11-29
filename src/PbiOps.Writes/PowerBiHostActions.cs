using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Microsoft.PowerBI.Api;
using Microsoft.PowerBI.Api.Models;
using PbiOps.Core.Changes;
using PbiOps.Core.Fleet;
using PbiOps.Core.Hosting;
using PbiOps.Core.Requests;
using PbiOps.PowerBi.Http;

namespace PbiOps.Writes;

/// <summary>
/// Asks a real Power BI for embed tokens and exports, through Microsoft's SDK.
/// Like the writer it cannot be built from outside this assembly: its one
/// constructor is internal, and the one door builds it from the permit it is
/// handed. Its requests pass a guard with
/// an allow-list of their own, four routes long, all scoped to a workspace.
/// </summary>
public sealed class PowerBiHostActions : IHostActions
{
    private static readonly Uri PowerBiBase = new($"https://{RouteAllowlist.PowerBiHost}");

    private readonly HttpClient _http;
    private readonly PowerBIClient _powerBi;

    internal PowerBiHostActions(TokenCredential credential, WriteScope scope, HttpMessageHandler network, IRequestLedger ledger, TimeProvider time)
    {
        var guard = new WriteGuard(scope, HostRouteAllowlist.Evaluate) { InnerHandler = network };
        _http = new HttpClient(new LedgerHandler(ledger, time) { InnerHandler = guard }, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(5) };

        var options = new PowerBIClientOptions { Transport = new HttpClientTransport(_http) };
        options.Retry.MaxRetries = 0;
        options.Diagnostics.IsTelemetryEnabled = false;
        options.Diagnostics.IsLoggingContentEnabled = false;
        options.Diagnostics.IsDistributedTracingEnabled = false;
        _powerBi = new PowerBIClient(credential, PowerBiBase, null, options);
    }

    public void Dispose() => _http.Dispose();

    public Task<EmbedGrant> CreateEmbedTokenAsync(EmbedRequest request, CancellationToken cancellationToken) => Guarded(async () =>
    {
        // The SDK takes "no identity" as null, though it does not say so in its signature.
        EffectiveIdentity? identity = null;
        if (!string.IsNullOrWhiteSpace(request.Username))
        {
            // Row-level security: the report is shown as this person, with these roles.
            identity = new EffectiveIdentity { Username = request.Username };
            foreach (var role in request.Roles) identity.Roles.Add(role);
            if (request.Kind == ReportKind.Paginated) identity.Reports.Add(request.ReportId.ToString());
            else if (request.SemanticModelId is { } modelId) identity.Datasets.Add(modelId.ToString());
        }

        var token = (await _powerBi.Reports.GenerateTokenInGroupAsync(
            request.WorkspaceId, request.ReportId, new GenerateTokenRequest(TokenAccessLevel.View, null, identity!, request.LifetimeMinutes), cancellationToken)).Value;
        return new EmbedGrant(token.Token, token.TokenId, token.Expiration);
    });

    public Task<PbiOps.Core.Hosting.ExportState> StartExportAsync(ExportRequest request, CancellationToken cancellationToken) => Guarded(async () =>
    {
        var export = new ExportReportRequest(request.Format.ToUpperInvariant() switch
        {
            "PDF" => FileFormat.PDF,
            "XLSX" => FileFormat.Xlsx,
            "DOCX" => FileFormat.Docx,
            "CSV" => FileFormat.CSV,
            "XML" => FileFormat.XML,
            "MHTML" => FileFormat.Mhtml,
            "IMAGE" => FileFormat.Image,
            "PPTX" => FileFormat.Pptx,
            "PNG" => FileFormat.PNG,
            _ => throw new ChangeFailedException($"\"{request.Format}\" is not a format Power BI exports to."),
        });

        if (request.Kind == ReportKind.Paginated)
        {
            export.PaginatedReportConfiguration = new PaginatedReportExportConfiguration();
            foreach (var (name, value) in request.Parameters)
            {
                export.PaginatedReportConfiguration.ParameterValues.Add(new ParameterValue { Name = name, Value = value });
            }
        }

        return ToState((await _powerBi.Reports.ExportToFileInGroupAsync(request.WorkspaceId, request.ReportId, export, cancellationToken)).Value);
    });

    public Task<PbiOps.Core.Hosting.ExportState?> GetExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken) => Guarded<PbiOps.Core.Hosting.ExportState?>(async () =>
    {
        try
        {
            return ToState((await _powerBi.Reports.GetExportToFileStatusInGroupAsync(workspaceId, reportId, exportId, cancellationToken)).Value);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    });

    public Task<byte[]?> ReadExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken) => Guarded<byte[]?>(async () =>
    {
        try
        {
            using var stream = (await _powerBi.Reports.GetFileOfExportToFileInGroupAsync(workspaceId, reportId, exportId, cancellationToken)).Value;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            return buffer.ToArray();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    });

    private static PbiOps.Core.Hosting.ExportState ToState(Export export) => new(
        export.Id,
        export.Status switch
        {
            Microsoft.PowerBI.Api.Models.ExportState.Succeeded => ExportStatus.Succeeded,
            Microsoft.PowerBI.Api.Models.ExportState.Failed => ExportStatus.Failed,
            _ => ExportStatus.Running,
        },
        export.PercentComplete ?? 0,
        export.ResourceFileExtension);

    /// <summary>Turns what Power BI or the guard answers into the same sentences the writer uses.</summary>
    private static async Task<T> Guarded<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (RequestFailedException failed)
        {
            var code = string.IsNullOrWhiteSpace(failed.ErrorCode) ? "" : $", {failed.ErrorCode}";
            throw failed.Status switch
            {
                // The wait is Power BI's own, when it named one. None is made up.
                429 => new TransientChangeException(
                    "Power BI asked to slow down.",
                    failed.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var seconds) == true && int.TryParse(seconds, out var parsed)
                        ? TimeSpan.FromSeconds(Math.Clamp(parsed, 1, 24 * 3600))
                        : null),
                408 or >= 500 => new TransientChangeException($"Power BI did not answer properly ({failed.Status})."),
                401 => new ChangeFailedException("Power BI did not accept the sign-in (401).", 401),
                403 => new ChangeFailedException($"The identity PBI-Ops uses is not allowed to do this (403{code}).", 403),
                _ => new ChangeFailedException($"Power BI refused this ({failed.Status}{code}).", failed.Status),
            };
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
}
