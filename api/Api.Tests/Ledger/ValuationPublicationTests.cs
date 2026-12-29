using Api.Data;
using Api.Ledger;
using Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class ValuationPublicationTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publication_blocks_late_staging_and_downgrade_preserves_existing_batches()
    {
        var name = $"publication_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(database.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var create = new NpgsqlCommand($"""CREATE DATABASE "{name}" TEMPLATE template0""", admin);
        await create.ExecuteNonQueryAsync(Ct);
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = name, Pooling = false };
            var options = new DbContextOptionsBuilder<AlizepDbContext>().UseNpgsql(connection.ConnectionString).Options;
            await using var db = new AlizepDbContext(options);
            var migrator = db.GetService<IMigrator>();
            const string previous = "20261229142117_ReportCleanupIndex";
            const string publication = "20261229170640_ValuationPublication";
            await migrator.MigrateAsync(publication, Ct);
            await migrator.MigrateAsync(previous, Ct);
            Assert.Equal(previous, (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
            await db.Database.MigrateAsync(Ct);

            var org = new Organisation { ClerkOrganisationId = $"org_{Guid.NewGuid():N}", BaseCurrency = "XAF",
                TimeZone = "UTC", CreatedAt = DateTimeOffset.UtcNow };
            var batch = new ValuationBatch { OrganisationId = org.Id, SourceRevision = 1 };
            db.Organisations.Add(org);
            db.LedgerRevisions.Add(new LedgerRevision { OrganisationId = org.Id, Number = 1, Operation = "initial",
                RecordedAt = DateTimeOffset.UtcNow, ActorId = "test", ChangedIds = [] });
            var group = new JournalGroup { OrganisationId = org.Id, Revision = 1, Reference = "fixture" };
            var journal = new LedgerJournal { OrganisationId = org.Id, GroupId = group.Id, Sequence = 1 };
            var version = new JournalVersion { OrganisationId = org.Id, JournalId = journal.Id, Revision = 1,
                EffectiveAt = org.CreatedAt, Kind = "expense", Facts = "{}" };
            var initial = new JournalValuation { OrganisationId = org.Id, VersionId = version.Id, Revision = 1 };
            db.AddRange(group, journal, version, initial);
            foreach (var amount in new[] { 1m, -1m })
            {
                var account = new LedgerAccount { OrganisationId = org.Id, Kind = "category", Classification = "expense",
                    Currency = "XAF", Code = amount > 0 ? "A" : "B", Name = "Test" };
                db.Add(account);
                db.Add(new JournalEntry { OrganisationId = org.Id, ValuationId = initial.Id, AccountId = account.Id,
                    Ordinal = amount > 0 ? 1 : 2, Currency = "XAF", Native = amount, Book = amount, Economic = amount });
            }
            db.ValuationBatches.Add(batch);
            await db.SaveChangesAsync(Ct);
            var preview = new CorrectionJob
            {
                OrganisationId = org.Id, Id = batch.Id, Actor = "clerk:test", SourceRevision = 1,
                CreatedAt = org.CreatedAt, DueAt = org.CreatedAt, Progress = "{}", RatePreview = true,
                State = "failed", Failure = "stale_revision"
            };
            db.CorrectionJobs.Add(preview);
            await db.SaveChangesAsync(Ct);
            var lostIdentity = await Assert.ThrowsAsync<PostgresException>(() =>
                migrator.MigrateAsync("20261229180908_StagedRatePreview", Ct));
            Assert.Contains("Cannot discard rate preview identities", lostIdentity.MessageText);
            Assert.True(await db.CorrectionJobs.AnyAsync(x => x.Id == batch.Id && x.RatePreview, Ct));
            db.CorrectionJobs.Remove(preview);
            await db.SaveChangesAsync(Ct);
            await using var writer = new AlizepDbContext(options);
            async Task Stage()
            {
                await writer.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "JournalValuations" ("OrganisationId", "Id", "VersionId", "BatchId", "PolicyVersion")
                    VALUES ({org.Id}, {Guid.NewGuid()}, {version.Id}, {batch.Id}, 1)
                    """, Ct);
            }
            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                db.LedgerRevisions.Add(new LedgerRevision { OrganisationId = org.Id, Number = 2, Operation = "journals.replayed",
                    RecordedAt = DateTimeOffset.UtcNow, ActorId = "test", ChangedIds = [] });
                batch.PublishedRevision = 2;
                await db.SaveChangesAsync(Ct);
                await using (var competing = await writer.Database.BeginTransactionAsync(Ct))
                {
                    await writer.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '500ms'", Ct);
                    var blocked = await Assert.ThrowsAsync<PostgresException>(Stage);
                    Assert.Equal(PostgresErrorCodes.LockNotAvailable, blocked.SqlState);
                }
                await tx.CommitAsync(Ct);
            }
            var sealedBatch = await Assert.ThrowsAsync<PostgresException>(Stage);
            Assert.Contains("private batch", sealedBatch.MessageText);
            await migrator.MigrateAsync(publication, Ct);
            var downgrade = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous, Ct));
            Assert.Contains("Cannot downgrade", downgrade.MessageText);
            Assert.Equal(publication, (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
            Assert.True(await db.ValuationBatches.AnyAsync(x => x.Id == batch.Id && x.PublishedRevision == 2, Ct));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""DROP DATABASE "{name}" """, admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
