using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PbiOps.Core.Usage;

namespace PbiOps.Data;

/// <summary>
/// Counts what PBI-Ops itself does with a report for the host product: embed tokens and exports.
/// Counting never gets in the way of the thing counted: a failure is logged and dropped.
/// </summary>
public sealed class UsageRecorder(FleetDbContext db, TimeProvider time, ILogger<UsageRecorder> logger)
{
    public async Task CountAsync(Guid reportId, Guid workspaceId, UsageKind kind, CancellationToken cancellationToken)
    {
        var day = UsagePeriod.Today(time.GetUtcNow());
        var (embeds, exports) = kind == UsageKind.Embed ? (1, 0) : (0, 1);

        try
        {
            // One statement, so two requests counted at the same moment both count.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                insert into report_usage (report_id, day, workspace_id, views, viewers, embeds, exports)
                values ({reportId}, {day}, {workspaceId}, 0, 0, {embeds}, {exports})
                on conflict (report_id, day) do update set
                    embeds = report_usage.embeds + excluded.embeds,
                    exports = report_usage.exports + excluded.exports
                """, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Counting a {Kind} of report {ReportId} failed.", kind, reportId);
        }
    }
}
