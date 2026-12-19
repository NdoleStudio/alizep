using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;
using Npgsql;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class ReadinessTests(PostgresFixture database)
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK, "ready")]
    [InlineData(false, HttpStatusCode.ServiceUnavailable, "unavailable")]
    public async Task Readiness_reports_connectivity_without_connection_details(
        bool reachable, HttpStatusCode expectedStatus, string expectedBodyStatus)
    {
        var connectionString = reachable
            ? database.ConnectionString
            : "Host=127.0.0.1;Port=1;Database=unreachable;Username=probe;Password=private;Timeout=1;Pooling=false";
        await using var factory = new FoundationFactory(connectionString);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(expectedBodyStatus, body.GetProperty("status").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Liveness_is_independent_of_database_connectivity(bool reachable)
    {
        await using var factory = new FoundationFactory(reachable
            ? database.ConnectionString
            : "Host=127.0.0.1;Port=1;Database=unreachable;Timeout=1;Pooling=false");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("ok", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Starting_host_and_probing_health_do_not_create_or_migrate_schema()
    {
        var databaseName = $"unmigrated_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(database.ConnectionString);
        await admin.OpenAsync(TestContext.Current.CancellationToken);
        // Other tests can hold pooled connections to template1, blocking a default clone.
        await using var create = new NpgsqlCommand($"""CREATE DATABASE "{databaseName}" TEMPLATE template0""", admin);
        await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(database.ConnectionString)
            {
                Database = databaseName, Pooling = false
            }.ConnectionString;
            await using var factory = new FoundationFactory(connectionString);
            using var client = factory.CreateClient();
            using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
            using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var tables = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'", connection);
            Assert.Equal(0L, await tables.ExecuteScalarAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""DROP DATABASE "{databaseName}" """, admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
