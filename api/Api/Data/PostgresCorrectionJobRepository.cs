using System.Text.Json;
using Api.Ledger;
using Api.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresCorrectionJobRepository(AlizepDbContext db, ILedgerStore store, TimeProvider clock)
    : ICorrectionJobRepository
{
    public void Add(CorrectionJob job)
    {
        db.ValuationBatches.Add(new ValuationBatch
        {
            OrganisationId = job.OrganisationId, Id = job.Id, SourceRevision = job.SourceRevision
        });
        db.CorrectionJobs.Add(job);
    }

    public Task<CorrectionJob?> FindAsync(Guid org, Guid id, CancellationToken ct) =>
        db.CorrectionJobs.AsNoTracking().SingleOrDefaultAsync(x => x.OrganisationId == org && x.Id == id, ct);

    public Task<ReportDelivery[]> DueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.CorrectionJobs.Where(x => (x.State == "queued" || x.State == "running") && x.DueAt <= now)
            .OrderBy(x => x.DueAt).ThenBy(x => x.Id).Take(10)
            .Select(x => new ReportDelivery(x.OrganisationId, x.Id, x.Chunk, x.Dispatch, true)).ToArrayAsync(ct);

    public async Task PruneAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var retired = await db.Database.ExecuteSqlRawAsync("""
            WITH stale AS (
                SELECT j."OrganisationId", j."Id", o."DisabledAt" IS NOT NULL AS disabled
                FROM "CorrectionJobs" j JOIN "Organisations" o ON o."Id" = j."OrganisationId"
                WHERE ((j."State" = 'failed' AND j."Failure" = 'delivery_exhausted') OR j."State" = 'preview')
                  AND (o."DisabledAt" IS NOT NULL OR EXISTS (SELECT 1 FROM "LedgerRevisions" r
                    WHERE r."OrganisationId" = j."OrganisationId" AND r."Number" > j."SourceRevision"))
                ORDER BY j."Id" LIMIT 10 FOR UPDATE OF j SKIP LOCKED
            )
            UPDATE "CorrectionJobs" j SET "State" = 'failed', "Failure" = CASE WHEN stale.disabled THEN 'organisation_disabled' ELSE 'stale_revision' END,
                "Progress" = jsonb_build_object('cleanup', true)
            FROM stale WHERE j."OrganisationId" = stale."OrganisationId" AND j."Id" = stale."Id"
            """, ct);
        var pending = await db.CorrectionJobs.FromSqlRaw("""
            SELECT * FROM "CorrectionJobs" WHERE "State" = 'failed' AND "Progress" = '{{"cleanup":true}}'::jsonb
            ORDER BY "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToArrayAsync(ct);
        if (pending is not [var job])
        {
            if (retired > 0) await tx.CommitAsync(ct);
            return;
        }
        var valuations = db.JournalValuations.Where(x => x.OrganisationId == job.OrganisationId && x.BatchId == job.Id);
        var ids = await valuations.OrderBy(x => x.VersionId).Select(x => x.Id).Take(128).ToArrayAsync(ct);
        await db.JournalEntries.Where(x => x.OrganisationId == job.OrganisationId && ids.Contains(x.ValuationId))
            .ExecuteDeleteAsync(ct);
        await valuations.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
        if (ids.Length < 128)
        {
            job.Progress = "{}";
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<ReportDelivery?> ReserveAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.CorrectionJobs.FromSqlInterpolated($"""
            UPDATE "CorrectionJobs" SET "Dispatch" = "Dispatch" + 1, "DueAt" = {now.AddMinutes(5)},
                "State" = CASE WHEN "Attempts" >= 8 THEN 'failed' ELSE 'queued' END,
                "Failure" = CASE WHEN "Attempts" >= 8 THEN 'delivery_exhausted' ELSE NULL END
            WHERE "OrganisationId" = {org} AND "Id" = {id} AND "State" IN ('queued','running') AND "DueAt" <= {now}
            RETURNING *
            """).AsNoTracking().ToArrayAsync(ct);
        return rows is [{ State: "queued" } job] ? new ReportDelivery(org, id, job.Chunk, job.Dispatch, true) : null;
    }

    public async Task RecordFailureAsync(ReportDelivery delivery, CancellationToken ct) =>
        await db.CorrectionJobs.Where(x => x.OrganisationId == delivery.OrganisationId && x.Id == delivery.JobId
            && x.Chunk == delivery.Chunk && x.Dispatch == delivery.Dispatch && x.State == "queued")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Attempts, x => x.Attempts + 1), ct);

    public async Task<CorrectionJob?> ClaimAsync(ReportDelivery delivery, DateTimeOffset now, CancellationToken ct)
    {
        if (!delivery.Correction || delivery.Dispatch <= 0) return null;
        var rows = await db.CorrectionJobs.FromSqlInterpolated($"""
            UPDATE "CorrectionJobs" SET "Dispatch" = "Dispatch" + 1, "DueAt" = {now.AddMinutes(3)},
                "State" = 'running', "Attempts" = "Attempts" + 1
            WHERE "OrganisationId" = {delivery.OrganisationId} AND "Id" = {delivery.JobId}
              AND "State" = 'queued' AND "Chunk" = {delivery.Chunk} AND "Dispatch" >= {delivery.Dispatch} AND "Attempts" < 8
            RETURNING *
            """).AsNoTracking().ToArrayAsync(ct);
        return rows.SingleOrDefault();
    }

    public async Task<bool> ResumeAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.CorrectionJobs.Where(x => x.OrganisationId == org && x.Id == id && x.State == "failed"
                && x.Failure == "delivery_exhausted")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, "queued").SetProperty(x => x.Attempts, 0)
                .SetProperty(x => x.Failure, (string?)null).SetProperty(x => x.DueAt, now), ct) == 1;

    public Task<ReplayEvent[]> NextAsync(CorrectionJob job, ReplayProgress progress, int take, CancellationToken ct)
    {
        var replaced = progress.Versions.Keys.ToArray();
        var wallets = progress.Wallets.Select(x => x.ToString()).ToArray();
        return db.Database.SqlQuery<ReplayEvent>($"""
            SELECT v."JournalId", v."Id" AS "VersionId", v."Revision" AS "Version", j."Sequence",
                   v."EffectiveAt", v."Kind", v."Facts"::text AS "Facts"
            FROM "JournalVersions" v JOIN "Journals" j
              ON j."OrganisationId" = v."OrganisationId" AND j."Id" = v."JournalId"
            WHERE v."OrganisationId" = {job.OrganisationId} AND v."Revision" <= {job.SourceRevision}
              AND v."EffectiveAt" >= {progress.Start} AND v."Kind" <> 'void' AND NOT (v."JournalId" = ANY({replaced}))
              AND (v."Facts"->>'walletId' = ANY({wallets}) OR v."Facts"->>'destinationWalletId' = ANY({wallets}))
              AND ({progress.Last}::timestamptz IS NULL OR (v."EffectiveAt", j."Sequence") >
                   ({progress.Last}::timestamptz, {progress.LastSequence}))
              AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = v."OrganisationId"
                  AND n."JournalId" = v."JournalId" AND n."Revision" > v."Revision" AND n."Revision" <= {job.SourceRevision})
            ORDER BY v."EffectiveAt", j."Sequence" LIMIT {take}
            """).ToArrayAsync(ct);
    }

    public Task<WalletPosition> BeforeAsync(Guid org, Guid wallet, long revision, DateTimeOffset at, long sequence, CancellationToken ct) =>
        PostgresStatementRepository.PositionAsync(db, org, wallet, revision, at, sequence, ct);

    public async Task<bool> ApplyAsync(CorrectionJob claim, ReplayChunk? chunk, string? failure, CancellationToken ct)
    {
        var org = await db.Organisations.AsNoTracking().SingleAsync(x => x.Id == claim.OrganisationId, ct);
        await using var tx = await store.BeginWriteAsync(org.ClerkOrganisationId, ct);
        var rows = await db.CorrectionJobs.FromSqlInterpolated($"""
            SELECT * FROM "CorrectionJobs" WHERE "OrganisationId" = {org.Id} AND "Id" = {claim.Id} FOR UPDATE
            """).ToArrayAsync(ct);
        var job = rows.Single();
        var now = clock.GetUtcNow();
        if (job.State != "running" || job.Dispatch != claim.Dispatch || job.Chunk != claim.Chunk || job.DueAt <= now)
            return false;
        if (!await store.IsActiveAsync(org.Id, org.ClerkOrganisationId, ct)) failure = "organisation_disabled";
        else if (await store.RevisionAsync(org.Id, ct) != job.SourceRevision) failure = "stale_revision";
        if (failure is not null)
        {
            job.State = "failed";
            job.Failure = failure;
            job.Progress = """{"cleanup":true}""";
        }
        else if (chunk is not null)
        {
            foreach (var price in chunk.Staged)
            {
                db.JournalValuations.Add(price.Valuation);
                db.JournalEntries.AddRange(price.Entries);
            }
            job.Chunk++;
            job.Evaluated += chunk.Count;
            job.Attempts = 0;
            job.DueAt = now;
            job.State = !chunk.Complete ? "queued" : chunk.Progress.Schedule is null ? "completed" : "preview";
            job.Progress = job.State == "completed" ? "{}" : JsonSerializer.Serialize(chunk.Progress, JsonSerializerOptions.Web);
            if (job.State == "completed") await PublishAsync(job, chunk.Progress, now, ct);
        }
        await tx.CommitAsync(ct);
        return job.State == "queued";
    }

    public async Task<RatePoint?> ConfirmRateAsync(Guid org, Guid id, string actor, long revision, DateTimeOffset now, CancellationToken ct)
    {
        var job = await db.CorrectionJobs.SingleOrDefaultAsync(x => x.OrganisationId == org && x.Id == id &&
            x.RatePreview && x.Actor == actor && x.SourceRevision == revision && x.State == "preview", ct);
        if (job is null) return null;
        var progress = JsonSerializer.Deserialize<ReplayProgress>(job.Progress, JsonSerializerOptions.Web)!;
        var point = progress.Schedule!.Point;
        if (point.Id != job.Id || point.OrganisationId != org || point.Revision != revision + 1 ||
            progress.Preview?.Revision != revision) throw new InvalidOperationException("Invalid rate preview.");
        db.RatePoints.Add(point);
        job.State = "completed";
        job.Progress = "{}";
        await PublishAsync(job, progress, now, ct);
        return point;
    }

    private async Task PublishAsync(CorrectionJob job, ReplayProgress progress, DateTimeOffset now, CancellationToken ct)
    {
        var org = job.OrganisationId;
        var revision = job.SourceRevision + 1;
        var batch = await db.ValuationBatches.SingleAsync(x => x.OrganisationId == org && x.Id == job.Id, ct);
        if (batch.SourceRevision != job.SourceRevision || batch.PublishedRevision.HasValue)
            throw new InvalidOperationException("Invalid correction publication boundary.");
        if (progress.NewGroup is not null) db.JournalGroups.Add(progress.NewGroup);
        db.Journals.AddRange(progress.Insertions);
        db.JournalVersions.AddRange(progress.Versions.Values);
        foreach (var price in progress.Initial)
        {
            db.JournalValuations.Add(price.Valuation);
            db.JournalEntries.AddRange(price.Entries);
        }
        var wallets = progress.Wallets.ToArray();
        var accounts = await db.LedgerAccounts.Where(x => x.OrganisationId == org && wallets.Contains(x.Id)).ToArrayAsync(ct);
        foreach (var account in accounts)
        {
            var balance = progress.Balances[account.Id];
            account.RestorePosition(new WalletPosition(balance.Native, balance.Book), balance.Last);
        }
        PostgresLedgerStore.RecordRevision(db, new LedgerRevision
        {
            OrganisationId = org, Number = revision, RecordedAt = now, ActorId = job.Actor,
            Operation = "journals.replayed", EffectiveFrom = progress.Start,
            ChangedIds = progress.Changed.Concat(wallets).Concat(progress.Versions.Keys).Distinct().ToArray()
        }, new AuditEvent
        {
            OrganisationId = org, TargetId = job.Id.ToString(), RecordedAt = now,
            ActorId = job.Actor, Action = job.RatePreview ? "ratePreview.published" : "correctionJob.completed"
        });
        // Persist the final private chunk before sealing the batch in the same transaction.
        await db.SaveChangesAsync(ct);
        batch.PublishedRevision = revision;
    }
}
