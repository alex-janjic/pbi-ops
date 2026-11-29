using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using PbiOps.Core.Hosting;

namespace PbiOps.Simulator;

/// <summary>
/// Embed tokens and exports for the demo fleet. The token opens nothing and
/// the file is a few lines of text: they have the shape of the real thing, so
/// the product calling PBI-Ops can be built and tried without a tenant.
/// </summary>
public sealed class SimulatedHostActions(TimeProvider time) : IHostActions
{
    // Exports live for as long as the server does; a real export is kept by Power BI for a while too.
    private static readonly ConcurrentDictionary<string, (Guid ReportId, string Format, byte[] File, int Polls)> Exports = new();

    public void Dispose() { }

    public Task<EmbedGrant> CreateEmbedTokenAsync(EmbedRequest request, CancellationToken cancellationToken)
    {
        var minutes = Math.Clamp(request.LifetimeMinutes ?? 60, 1, 60);
        return Task.FromResult(new EmbedGrant(
            "simulated." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)), Guid.NewGuid(), time.GetUtcNow().AddMinutes(minutes)));
    }

    public Task<ExportState> StartExportAsync(ExportRequest request, CancellationToken cancellationToken)
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var text = new StringBuilder()
            .AppendLine("PBI-Ops demo export")
            .AppendLine($"Report: {request.ReportId}")
            .AppendLine($"Format: {request.Format}");
        foreach (var (name, value) in request.Parameters) text.AppendLine($"{name} = {value}");

        Exports[id] = (request.ReportId, request.Format.ToUpperInvariant(), Encoding.UTF8.GetBytes(text.ToString()), 1);
        return Task.FromResult(new ExportState(id, ExportStatus.Running, 0, null));
    }

    public Task<ExportState?> GetExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken)
    {
        if (!Exports.TryGetValue(exportId, out var export) || export.ReportId != reportId) return Task.FromResult<ExportState?>(null);

        // The first look finds it still running, as a real export would be.
        if (export.Polls > 0)
        {
            Exports[exportId] = export with { Polls = export.Polls - 1 };
            return Task.FromResult<ExportState?>(new ExportState(exportId, ExportStatus.Running, 50, null));
        }

        return Task.FromResult<ExportState?>(new ExportState(exportId, ExportStatus.Succeeded, 100, "." + export.Format.ToLowerInvariant()));
    }

    public Task<byte[]?> ReadExportAsync(Guid workspaceId, Guid reportId, string exportId, CancellationToken cancellationToken) =>
        Task.FromResult(Exports.TryGetValue(exportId, out var export) && export.ReportId == reportId && export.Polls == 0 ? export.File : null);
}
