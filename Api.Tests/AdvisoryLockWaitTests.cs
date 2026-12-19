using Api.Tests.Support;
using Npgsql;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class AdvisoryLockWaitTests(PostgresFixture database)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unrelated_blocked_lock_does_not_release_the_barrier(bool otherDatabase)
    {
        var ct = TestContext.Current.CancellationToken;
        var unrelated = "organisation:unrelated_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        if (otherDatabase)
            settings.Database = settings.Database == "postgres" ? "template1" : "postgres";
        await using var owner = new NpgsqlConnection(settings.ConnectionString);
        await using var waiter = new NpgsqlConnection(settings.ConnectionString);
        await owner.OpenAsync(ct);
        await waiter.OpenAsync(ct);
        await using var transaction = await owner.BeginTransactionAsync(ct);
        await using var held = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", owner, transaction);
        held.Parameters.AddWithValue("key", unrelated);
        await held.ExecuteNonQueryAsync(ct);
        await using var blocked = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", waiter);
        blocked.Parameters.AddWithValue("key", unrelated);
        var waiting = blocked.ExecuteNonQueryAsync(ct);
        try
        {
            await AdvisoryLockWait.ForRequestOrLock(settings.ConnectionString, unrelated, waiting, ct);
            Assert.False(waiting.IsCompleted);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AdvisoryLockWait.ForRequestOrLock(
                database.ConnectionString, otherDatabase ? unrelated : "organisation:expected_" + Guid.NewGuid().ToString("N"),
                waiting, deadline.Token));
            Assert.False(waiting.IsCompleted);
        }
        finally
        {
            await transaction.RollbackAsync(ct);
            await waiting;
        }
    }

    [Fact]
    public async Task Completed_request_does_not_wait_for_a_lock()
    {
        await AdvisoryLockWait.ForRequestOrLock(database.ConnectionString, "organisation:absent", Task.CompletedTask,
            TestContext.Current.CancellationToken);
    }
}
