using System.Reflection;
using Microsoft.EntityFrameworkCore;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="Name">Product name.</param>
/// <param name="Version">Server version.</param>
/// <param name="Database">"ok" when the database answers, otherwise "unavailable".</param>
/// <param name="SetupCompleted">False until the setup flow has been finished.</param>
/// <param name="ServerTime">Current server time in UTC.</param>
public sealed record StatusResponse(
    string Name,
    string Version,
    string Database,
    bool SetupCompleted,
    DateTimeOffset ServerTime);

public static class StatusEndpoints
{
    private static readonly string ServerVersion =
        typeof(StatusEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static IEndpointRouteBuilder MapStatusEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/status", GetStatus)
            .WithName("GetStatus")
            .WithSummary("Says whether the server and its database are up, and whether setup is finished.")
            .WithTags("Status")
            .AllowAnonymous();
        return routes;
    }

    private static async Task<StatusResponse> GetStatus(
        FleetDbContext db,
        TimeProvider time,
        ILogger<StatusResponse> logger,
        CancellationToken cancellationToken)
    {
        var database = "ok";
        var setupCompleted = false;

        try
        {
            setupCompleted = await db.Installations
                .Select(x => x.SetupCompletedAt != null)
                .SingleOrDefaultAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Status check could not reach the database.");
            database = "unavailable";
        }

        return new StatusResponse("PBI-Ops", ServerVersion, database, setupCompleted, time.GetUtcNow());
    }
}
