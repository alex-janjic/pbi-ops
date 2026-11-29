using Microsoft.EntityFrameworkCore;
using PbiOps.Data;
using PbiOps.Server.Auth;

namespace PbiOps.Server;

/// <summary>
/// Brings the database up to date before the server accepts requests, and
/// prints the setup code while the installation has no owner.
/// Not registered while the build writes the OpenAPI document, which runs without a database.
/// </summary>
internal sealed class DatabaseInitializer(
    IServiceProvider services,
    TimeProvider time,
    SetupCode setupCode,
    ILogger<DatabaseInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await services.InitializeFleetDatabaseAsync(time, cancellationToken);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();
        var needsOwner = await db.Installations.AnyAsync(x => x.OwnerClaimedAt == null, cancellationToken);

        if (needsOwner)
        {
            logger.LogWarning(
                "This installation has no owner yet. Setup code: {SetupCode}  Open the admin UI and enter it to create the owner account.",
                setupCode.Display);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
