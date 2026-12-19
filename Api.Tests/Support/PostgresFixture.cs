using Api.Data;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Api.Tests.Support;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:18.6").Build();

    public string ConnectionString => database.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await database.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public AlizepDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AlizepDbContext>().UseNpgsql(ConnectionString).Options);

    public async ValueTask DisposeAsync() => await database.DisposeAsync();
}

[CollectionDefinition("Postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>;
