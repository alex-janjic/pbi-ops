using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PbiOps.Data;

namespace PbiOps.Server.Api;

/// <param name="CreatedAt">When this installation first started.</param>
/// <param name="OwnerClaimedAt">When the owner account was created.</param>
/// <param name="SetupCompletedAt">When the setup flow was finished, or null.</param>
public sealed record InstallationResponse(
    DateTimeOffset CreatedAt,
    DateTimeOffset? OwnerClaimedAt,
    DateTimeOffset? SetupCompletedAt);

public static class InstallationEndpoints
{
    public static IEndpointRouteBuilder MapInstallationEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/installation", GetInstallation)
            .WithName("GetInstallation")
            .WithSummary("How far this installation is through setup. Signed-in operators only.")
            .Produces(StatusCodes.Status401Unauthorized)
            .WithTags("Installation");
        return routes;
    }

    private static async Task<Ok<InstallationResponse>> GetInstallation(
        FleetDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await db.Installations
            .Select(x => new InstallationResponse(x.CreatedAt, x.OwnerClaimedAt, x.SetupCompletedAt))
            .SingleAsync(cancellationToken));
}
