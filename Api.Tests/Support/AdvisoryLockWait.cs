using Npgsql;

namespace Api.Tests.Support;

internal static class AdvisoryLockWait
{
    public static async Task ForRequestOrLock(string connectionString, string key, Task request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(timeout.Token);
        while (!request.IsCompleted)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1 FROM pg_locks
                    WHERE locktype = 'advisory' AND NOT granted
                      AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                      AND classid::bigint = ((hashtextextended(@key, 0) >> 32) & 4294967295)
                      AND objid::bigint = (hashtextextended(@key, 0) & 4294967295)
                      AND objsubid = 1)
                """, connection);
            command.Parameters.AddWithValue("key", key);
            if ((bool)(await command.ExecuteScalarAsync(timeout.Token))!)
                return;
            await Task.Delay(20, timeout.Token);
        }
    }
}
