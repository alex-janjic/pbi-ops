using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Core.Installations;
using PbiOps.Core.Requests;

namespace PbiOps.Data;

public static class FleetDataExtensions
{
    public const string ConnectionStringName = "Fleet";

    /// <summary>Registers the database, reading the connection string from configuration when first used.</summary>
    public static IServiceCollection AddFleetData(this IServiceCollection services) =>
        services
            .AddSingleton<IRequestLedger, DbRequestLedger>()
            .AddScoped<TenantContext>()
            .AddScoped<Sync.EstateImporter>()
            .AddScoped<CustomerAssigner>()
            .AddScoped<CatalogReader>()
            .AddScoped<ConnectionUsageReader>()
            .AddScoped<FindingsReader>()
            .AddScoped<SubscriptionReader>()
            .AddScoped<FleetEvents>()
            .AddScoped<FleetAlerts>()
            .AddScoped<UsageRecorder>()
            .AddScoped<UsageReader>()
            .AddScoped<FreshnessReader>()
            .AddScoped<Changes.PlanFactsReader>()
            .AddScoped<Changes.PlanExecutor>()
            .AddScoped<Core.Changes.IReleaseStore, Changes.ReleaseStore>()
            .AddSingleton(new Changes.PlanEngineOptions())
            .AddSingleton<Core.Changes.IOperationJournal, Changes.DbOperationJournal>()
            .AddDbContext<FleetDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>()
                .GetConnectionString(ConnectionStringName);

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "No database is configured. Set ConnectionStrings__Fleet to a PostgreSQL connection string.");
            }

            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
        });

    /// <summary>
    /// Applies pending migrations and makes sure the installation row exists.
    /// Safe to run on every start.
    /// </summary>
    public static async Task InitializeFleetDatabaseAsync(
        this IServiceProvider services,
        TimeProvider time,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        await db.Database.MigrateAsync(cancellationToken);

        if (!await db.Installations.AnyAsync(cancellationToken))
        {
            db.Installations.Add(Installation.Create(time.GetUtcNow()));
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
