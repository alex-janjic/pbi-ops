using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PbiOps.Data;

namespace PbiOps.Tests;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseTests(PostgresFixture postgres)
{
    private async Task<ServiceProvider> BuildServicesAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        return new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"ConnectionStrings:{FleetDataExtensions.ConnectionStringName}"] = connectionString,
                })
                .Build())
            .AddFleetData()
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Migrations_apply_to_an_empty_database_and_match_the_model()
    {
        await using var services = await BuildServicesAsync();
        await services.InitializeFleetDatabaseAsync(TimeProvider.System, TestContext.Current.CancellationToken);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        (await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        db.Database.HasPendingModelChanges().ShouldBeFalse("the model changed without a new migration");
    }

    [Fact]
    public async Task Initializing_twice_keeps_exactly_one_installation()
    {
        await using var services = await BuildServicesAsync();
        await services.InitializeFleetDatabaseAsync(TimeProvider.System, TestContext.Current.CancellationToken);
        await services.InitializeFleetDatabaseAsync(TimeProvider.System, TestContext.Current.CancellationToken);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        var installation = await db.Installations.SingleAsync(TestContext.Current.CancellationToken);
        installation.IsSetupCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_installation_row_is_rejected_by_the_database()
    {
        await using var services = await BuildServicesAsync();
        await services.InitializeFleetDatabaseAsync(TimeProvider.System, TestContext.Current.CancellationToken);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FleetDbContext>();

        var insert = () => db.Database.ExecuteSqlRawAsync(
            "insert into installation (id, created_at) values (2, now())",
            TestContext.Current.CancellationToken);

        await insert.ShouldThrowAsync<Npgsql.PostgresException>();
    }
}
