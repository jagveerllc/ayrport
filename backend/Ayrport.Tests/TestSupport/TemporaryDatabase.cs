using Npgsql;

namespace Ayrport.Tests.TestSupport;

/// <summary>An empty PostgreSQL database on the <c>AYRPORT_TEST_POSTGRES</c> server, dropped on dispose.</summary>
public sealed class TemporaryDatabase(string adminConnection, string name) : IAsyncDisposable
{
    public string ConnectionString { get; } = new NpgsqlConnectionStringBuilder(adminConnection)
    {
        Database = name
    }.ConnectionString;

    public static async Task<TemporaryDatabase> CreateAsync(string connection)
    {
        var name = "ayrport_test_" + Guid.NewGuid().ToString("N")[..16];
        var admin = new NpgsqlConnectionStringBuilder(connection) { Database = "postgres" };
        await using var db = new NpgsqlConnection(admin.ConnectionString);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", db);
        await command.ExecuteNonQueryAsync();
        return new TemporaryDatabase(connection, name);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        var admin = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = "postgres" };
        await using var db = new NpgsqlConnection(admin.ConnectionString);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", db);
        await command.ExecuteNonQueryAsync();
    }
}
