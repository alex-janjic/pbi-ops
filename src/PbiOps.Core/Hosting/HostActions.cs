using PbiOps.Core.Changes;
using PbiOps.Core.Connections;
using PbiOps.Core.Fleet;

namespace PbiOps.Core.Hosting;

/// <param name="Username">Who the report is shown to, for row-level security. Null when the report has none.</param>
/// <param name="Roles">The row-level security roles to apply.</param>
/// <param name="LifetimeMinutes">How long the token should live. Power BI may shorten it, never lengthen it.</param>
public sealed record EmbedRequest(
    Guid WorkspaceId, Guid ReportId, ReportKind Kind, Guid? SemanticModelId, string? Username, IReadOnlyList<string> Roles, int? LifetimeMinutes);

/// <summary>A token a browser uses to show one report. It grants nothing else.</summary>
public sealed record EmbedGrant(string Token, Guid TokenId, DateTimeOffset ExpiresAt);

/// <param name="Format">"PDF", "XLSX", "DOCX", "CSV", "PPTX", "PNG", "XML", "MHTML" or "IMAGE".</param>
/// <param name="Parameters">Report parameters, for a paginated report. A parameter that takes several values is repeated.</param>
public sealed record ExportRequest(Guid WorkspaceId, Guid ReportId, ReportKind Kind, string Format, IReadOnlyList<KeyValuePair<string, string>> Parameters);

public enum ExportStatus
{
    Running,
    Succeeded,
    Failed,
}

/// <param name="Id">What to ask about the export by.</param>
/// <param name="PercentComplete">0 to 100.</param>
/// <param name="FileExtension">The extension of the finished file, with its dot, once known.</param>
public sealed record ExportState(string Id, ExportStatus Status, int PercentComplete, string? FileExtension);

/// <summary>
/// What the product showing the reports asks Power BI for through PBI-Ops:
/// a token to embed a report, and a report as a file. Neither changes anything
/// in Power BI, but neither is a read either: each is a request that makes
/// Power BI do something. So they go with changes: the real one is handed out
/// only where the connection's owner allows changes, and for the same workspaces.
/// </summary>
public interface IHostActions : IDisposable
{
    Task<EmbedGrant> CreateEmbedTokenAsync(EmbedRequest request, CancellationToken cancellationToken);

    Task<ExportState> StartExportAsync(ExportRequest request, CancellationToken cancellationToken);

    /// <summary>Null when there is no such export.</summary>
    Task<ExportState?> GetExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken);

    /// <summary>The finished file. Null when there is no such export or it has not finished.</summary>
    Task<byte[]?> ReadExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken);
}

/// <summary>Hands out the host actions for a connection, where they are allowed to exist.</summary>
public interface IHostActionsFactory
{
    /// <summary>Whether tokens and exports can be asked for on this connection at all.</summary>
    ChangeLock LockFor(Connection connection);

    /// <summary>Whether they can be asked for a report in this workspace.</summary>
    Task<ChangeLock> LockForAsync(Connection connection, Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>Null when it is locked. There is then no object in the process that could ask Power BI for a token or an export.</summary>
    Task<IHostActions?> TryCreateAsync(Connection connection, Guid workspaceId, CancellationToken cancellationToken);
}
