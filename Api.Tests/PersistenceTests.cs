using Api.Data;
using Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class PersistenceTests(PostgresFixture database)
{
    private static readonly DateTimeOffset Timestamp = new(2026, 10, 7, 12, 34, 56, TimeSpan.Zero);

    [Fact]
    public async Task Foundation_entities_round_trip_with_utc_timestamps_and_nullable_lifecycle_dates()
    {
        await using var db = database.CreateContext();
        var organisation = NewOrganisation();
        var key = NewKey(organisation.Id);
        var audit = NewAudit(organisation.Id);
        var deletion = new ClerkDeletion
        {
            ClerkOrganisationId = $"org_deleted_{Guid.NewGuid():N}", RecordedAt = Timestamp
        };
        var receipt = new WebhookReceipt
        {
            Id = $"msg_{Guid.NewGuid():N}", EventType = "organization.deleted", ProcessedAt = Timestamp
        };
        db.AddRange(organisation, key, audit, deletion, receipt);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();

        var storedOrganisation = await db.Organisations.SingleAsync(x => x.Id == organisation.Id, TestContext.Current.CancellationToken);
        Assert.Equal(7, storedOrganisation.Id.Version);
        Assert.Equal(organisation.ClerkOrganisationId, storedOrganisation.ClerkOrganisationId);
        Assert.Equal("XAF", storedOrganisation.BaseCurrency);
        Assert.Equal("Africa/Douala", storedOrganisation.TimeZone);
        Assert.Equal(Timestamp, storedOrganisation.CreatedAt);
        Assert.Equal(TimeSpan.Zero, storedOrganisation.CreatedAt.Offset);
        Assert.Null(storedOrganisation.DisabledAt);
        var storedKey = await db.ApiKeys.SingleAsync(x => x.Id == key.Id, TestContext.Current.CancellationToken);
        Assert.Equal(7, storedKey.Id.Version);
        Assert.Equal(organisation.Id, storedKey.OrganisationId);
        Assert.Equal("Reporting", storedKey.Name);
        Assert.Equal(key.SecretHash, storedKey.SecretHash);
        Assert.Equal(new[] { "financial:read", "financial:write" }, storedKey.Scopes);
        Assert.Equal("user_creator", storedKey.CreatedBy);
        Assert.Equal(Timestamp, storedKey.CreatedAt);
        Assert.Null(storedKey.RevokedAt);
        var storedAudit = await db.AuditEvents.SingleAsync(x => x.Id == audit.Id, TestContext.Current.CancellationToken);
        Assert.Equal(7, storedAudit.Id.Version);
        Assert.Equal(organisation.Id, storedAudit.OrganisationId);
        Assert.Equal("user_actor", storedAudit.ActorId);
        Assert.Equal("key.created", storedAudit.Action);
        Assert.Equal("target", storedAudit.TargetId);
        Assert.Equal(Timestamp, storedAudit.RecordedAt);
        Assert.Equal(Timestamp, (await db.ClerkDeletions.SingleAsync(
            x => x.ClerkOrganisationId == deletion.ClerkOrganisationId, TestContext.Current.CancellationToken)).RecordedAt);
        var storedReceipt = await db.WebhookReceipts.SingleAsync(x => x.Id == receipt.Id, TestContext.Current.CancellationToken);
        Assert.Equal("organization.deleted", storedReceipt.EventType);
        Assert.Equal(Timestamp, storedReceipt.ProcessedAt);

        storedOrganisation.DisabledAt = Timestamp.AddMinutes(1);
        storedKey.RevokedAt = Timestamp.AddMinutes(1);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();
        Assert.Equal(Timestamp.AddMinutes(1), (await db.Organisations.SingleAsync(
            x => x.Id == organisation.Id, TestContext.Current.CancellationToken)).DisabledAt);
        Assert.Equal(Timestamp.AddMinutes(1), (await db.ApiKeys.SingleAsync(
            x => x.Id == key.Id, TestContext.Current.CancellationToken)).RevokedAt);
    }

    [Fact]
    public async Task Clerk_organisation_mapping_is_unique()
    {
        await using var db = database.CreateContext();
        var first = NewOrganisation();
        var second = NewOrganisation();
        second.ClerkOrganisationId = first.ClerkOrganisationId;
        db.Organisations.AddRange(first, second);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        var postgres = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal("UX_Organisations_ClerkOrganisationId", postgres.ConstraintName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public async Task Secret_hash_must_be_exactly_32_bytes(int length)
    {
        await using var db = database.CreateContext();
        var organisation = NewOrganisation();
        db.Add(organisation);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var key = NewKey(organisation.Id);
        key.SecretHash = new byte[length];
        db.Add(key);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        var postgres = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, postgres.SqlState);
        Assert.Equal("CK_ApiKeys_SecretHashLength", postgres.ConstraintName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Organisation_foreign_keys_reject_missing_parents(bool apiKey)
    {
        await using var db = database.CreateContext();
        if (apiKey)
            db.Add(NewKey(Guid.CreateVersion7()));
        else
            db.Add(NewAudit(Guid.CreateVersion7()));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Organisation_deletion_is_restricted_by_dependent_rows(bool apiKey)
    {
        await using var db = database.CreateContext();
        var organisation = NewOrganisation();
        db.Add(organisation);
        if (apiKey)
            db.Add(NewKey(organisation.Id));
        else
            db.Add(NewAudit(organisation.Id));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"""DELETE FROM "Organisations" WHERE "Id" = {organisation.Id}""", TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, error.SqlState);
        Assert.Equal(apiKey ? "FK_ApiKeys_Organisations_OrganisationId" : "FK_AuditEvents_Organisations_OrganisationId",
            error.ConstraintName);
        Assert.True(await db.Organisations.AnyAsync(x => x.Id == organisation.Id, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lifecycle_message_identifiers_are_unique_without_a_local_organisation(bool deletion)
    {
        await using var db = database.CreateContext();
        var id = $"event_{Guid.NewGuid():N}";
        object NewRecord() => deletion
            ? new ClerkDeletion { ClerkOrganisationId = id, RecordedAt = Timestamp }
            : new WebhookReceipt { Id = id, EventType = "organization.deleted", ProcessedAt = Timestamp };
        db.Add(NewRecord());
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();
        db.Add(NewRecord());

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Theory]
    [InlineData("Organisations", "ClerkOrganisationId", 128)]
    [InlineData("Organisations", "BaseCurrency", 3)]
    [InlineData("Organisations", "TimeZone", 128)]
    [InlineData("ApiKeys", "Name", 100)]
    [InlineData("ApiKeys", "CreatedBy", 256)]
    [InlineData("AuditEvents", "ActorId", 256)]
    [InlineData("AuditEvents", "Action", 100)]
    [InlineData("AuditEvents", "TargetId", 256)]
    [InlineData("ClerkDeletions", "ClerkOrganisationId", 128)]
    [InlineData("WebhookReceipts", "Id", 256)]
    [InlineData("WebhookReceipts", "EventType", 100)]
    public async Task Text_columns_enforce_maximum_lengths_in_the_database(string table, string column, int length)
    {
        await using var db = database.CreateContext();
        var id = await SeedRowAsync(db, table);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        // Identifiers come only from the fixed InlineData above; values remain parameters.
        await using var command = new NpgsqlCommand(
            $"""UPDATE "{table}" SET "{column}" = @value WHERE "{(table == "ClerkDeletions" ? "ClerkOrganisationId" : "Id")}" = @id""",
            connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("value", new string('a', length));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        if (table == "ClerkDeletions" || table == "WebhookReceipts" && column == "Id")
            command.Parameters["id"].Value = new string('a', length);
        command.Parameters["value"].Value = new string('b', length + 1);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, error.SqlState);
    }

    [Theory]
    [InlineData("Organisations", "Id")]
    [InlineData("Organisations", "ClerkOrganisationId")]
    [InlineData("Organisations", "BaseCurrency")]
    [InlineData("Organisations", "TimeZone")]
    [InlineData("Organisations", "CreatedAt")]
    [InlineData("ApiKeys", "Id")]
    [InlineData("ApiKeys", "OrganisationId")]
    [InlineData("ApiKeys", "Name")]
    [InlineData("ApiKeys", "SecretHash")]
    [InlineData("ApiKeys", "Scopes")]
    [InlineData("ApiKeys", "CreatedAt")]
    [InlineData("ApiKeys", "CreatedBy")]
    [InlineData("AuditEvents", "Id")]
    [InlineData("AuditEvents", "OrganisationId")]
    [InlineData("AuditEvents", "ActorId")]
    [InlineData("AuditEvents", "Action")]
    [InlineData("AuditEvents", "TargetId")]
    [InlineData("AuditEvents", "RecordedAt")]
    [InlineData("ClerkDeletions", "ClerkOrganisationId")]
    [InlineData("ClerkDeletions", "RecordedAt")]
    [InlineData("WebhookReceipts", "Id")]
    [InlineData("WebhookReceipts", "EventType")]
    [InlineData("WebhookReceipts", "ProcessedAt")]
    public async Task Required_columns_reject_null_in_the_database(string table, string column)
    {
        await using var db = database.CreateContext();
        var id = await SeedRowAsync(db, table);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        // Identifiers come only from the fixed InlineData above.
        await using var command = new NpgsqlCommand(
            $"""UPDATE "{table}" SET "{column}" = NULL WHERE "{(table == "ClerkDeletions" ? "ClerkOrganisationId" : "Id")}" = @id""",
            connection);
        command.Parameters.AddWithValue("id", id);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, error.SqlState);
        Assert.Equal(column, error.ColumnName);
    }

    private static async Task<object> SeedRowAsync(AlizepDbContext db, string table)
    {
        var organisation = NewOrganisation();
        var key = NewKey(organisation.Id);
        var audit = NewAudit(organisation.Id);
        var deletion = new ClerkDeletion { ClerkOrganisationId = $"org_{Guid.NewGuid():N}", RecordedAt = Timestamp };
        var receipt = new WebhookReceipt { Id = $"msg_{Guid.NewGuid():N}", EventType = "organization.deleted", ProcessedAt = Timestamp };
        object entity = table switch
        {
            "Organisations" => organisation, "ApiKeys" => key, "AuditEvents" => audit,
            "ClerkDeletions" => deletion, "WebhookReceipts" => receipt,
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        if (table is "ApiKeys" or "AuditEvents")
            db.Add(organisation);
        db.Add(entity);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return entity switch
        {
            Organisation x => x.Id, ApiKey x => x.Id, AuditEvent x => x.Id,
            ClerkDeletion x => x.ClerkOrganisationId, WebhookReceipt x => x.Id,
            _ => throw new InvalidOperationException()
        };
    }

    private static Organisation NewOrganisation() => new()
    {
        ClerkOrganisationId = $"org_{Guid.NewGuid():N}", BaseCurrency = "XAF",
        TimeZone = "Africa/Douala", CreatedAt = Timestamp
    };

    private static ApiKey NewKey(Guid organisationId) => new()
    {
        OrganisationId = organisationId, Name = "Reporting", SecretHash = Enumerable.Range(0, 32).Select(x => (byte)x).ToArray(),
        Scopes = ["financial:read", "financial:write"], CreatedAt = Timestamp, CreatedBy = "user_creator"
    };

    private static AuditEvent NewAudit(Guid organisationId) => new()
    {
        OrganisationId = organisationId, ActorId = "user_actor", Action = "key.created",
        TargetId = "target", RecordedAt = Timestamp
    };
}
