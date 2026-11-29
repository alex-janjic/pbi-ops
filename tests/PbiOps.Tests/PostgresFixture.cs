using Npgsql;
using Testcontainers.PostgreSql;

namespace PbiOps.Tests;

/// <summary>
/// One throwaway PostgreSQL container for the test run. Each test asks for
/// its own empty database, so tests never see each other's data.
/// The image matches docker-compose.yml.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Every test gets its own database, and each database keeps a few pooled connections open for a
    // while. The default limit of 100 connections is not enough for the whole run.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:19-alpine")
        .WithCommand("-c", "max_connections=1000")
        .Build();
    private int _counter;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Interlocked.Increment(ref _counter)}";

        await using var connection = new NpgsqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"create database {name}", connection);
        await command.ExecuteNonQueryAsync();

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
