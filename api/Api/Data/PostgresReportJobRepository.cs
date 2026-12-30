using Api.Ledger;
using Api.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresReportJobRepository(AlizepDbContext db, ILedgerStore store, IDailyMovementRepository reports,
    TimeProvider clock)
    : IReportJobRepository
{
    public void Add(ReportJob job) => db.ReportJobs.Add(job);

    public Task<bool> ExistsAsync(Guid org, DateOnly date, long revision, CancellationToken ct) =>
        db.ReportJobs.AnyAsync(x => x.OrganisationId == org && x.Date == date && x.SourceRevision == revision, ct);

    public Task<ReportJob?> FindAsync(Guid org, Guid id, CancellationToken ct) =>
        db.ReportJobs.AsNoTracking().SingleOrDefaultAsync(x => x.OrganisationId == org && x.Id == id, ct);

    public Task<ReportJob?> LatestAsync(Guid org, DateOnly date, long revision, CancellationToken ct) =>
        db.ReportJobs.AsNoTracking().Where(x => x.OrganisationId == org && x.Date == date && x.SourceRevision <= revision)
            .OrderByDescending(x => x.SourceRevision).FirstOrDefaultAsync(ct);

    public async Task<MonthCoverage> MonthAsync(Guid org, DateOnly first, DateOnly last, long revision, CancellationToken ct) =>
        new(await db.DailyMovementReports.Where(x => x.OrganisationId == org && x.SourceRevision == revision
                && x.Date >= first && x.Date <= last).Select(x => x.Date).ToArrayAsync(ct),
            await db.ReportJobs.AsNoTracking().Where(x => x.OrganisationId == org && x.SourceRevision == revision
                && x.Date >= first && x.Date <= last).OrderBy(x => x.Date).ToArrayAsync(ct));

    public Task<ReportDelivery[]> DueAsync(DateTimeOffset now, CancellationToken ct) =>
        db.ReportJobs.Where(x => (x.State == "queued" || x.State == "running") && x.DueAt <= now)
            .OrderBy(x => x.DueAt).ThenBy(x => x.Id).Take(20)
            .Select(x => new ReportDelivery(x.OrganisationId, x.Id, x.Chunk, x.Dispatch)).ToArrayAsync(ct);

    // Only discard private rows if synchronous publication won the race for this date and revision.
    public async Task PruneSupersededAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pending = await db.ReportJobs.FromSqlRaw("""
            SELECT * FROM "ReportJobs" WHERE "CleanupPending" AND "State" = 'completed' AND "PublicationId" <> "Id"
            ORDER BY "Id", "OrganisationId" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).AsNoTracking().ToArrayAsync(ct);
        if (pending is not [var job]) return;
        var rows = db.ReportSubtotals.Where(x => x.OrganisationId == job.OrganisationId && x.JobId == job.Id);
        var ids = await rows.OrderBy(x => x.AccountId).Select(x => x.AccountId).Take(513).ToArrayAsync(ct);
        var batch = ids.Take(512).ToArray();
        await rows.Where(x => batch.Contains(x.AccountId)).ExecuteDeleteAsync(ct);
        if (ids.Length <= 512)
            await db.ReportJobs.Where(x => x.OrganisationId == job.OrganisationId && x.Id == job.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.CleanupPending, false), ct);
        await tx.CommitAsync(ct);
    }

    public async Task<ReportDelivery?> ReserveAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        // The job row doubles as an outbox. A lost enqueue becomes eligible again after this deadline.
        var due = now.AddMinutes(5);
        var reservations = await db.Database.SqlQuery<Reservation>($"""
            UPDATE "ReportJobs" SET "Dispatch" = "Dispatch" + 1,
                "State" = CASE WHEN "Attempts" >= 8 THEN 'failed' ELSE 'queued' END,
                "Failure" = CASE WHEN "Attempts" >= 8 THEN 'delivery_exhausted' ELSE NULL END, "DueAt" = {due}
            WHERE "OrganisationId" = {org} AND "Id" = {id} AND "DueAt" <= {now} AND "State" IN ('queued', 'running')
            RETURNING "State", "Chunk", "Dispatch"
            """).ToArrayAsync(ct);
        return reservations is [{ State: "queued" } reservation]
            ? new ReportDelivery(org, id, reservation.Chunk, reservation.Dispatch) : null;
    }

    private sealed record Reservation(string State, int Chunk, long Dispatch);

    public async Task RecordDispatchFailureAsync(ReportDelivery delivery, CancellationToken ct) =>
        await db.ReportJobs.Where(x => x.OrganisationId == delivery.OrganisationId && x.Id == delivery.JobId
            && x.State == "queued" && x.Chunk == delivery.Chunk && x.Dispatch == delivery.Dispatch)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Attempts, x => x.Attempts + 1), ct);

    public async Task<ReportJob?> ClaimAsync(ReportDelivery delivery, DateTimeOffset now, CancellationToken ct)
    {
        if (delivery.Dispatch <= 0) return null;
        // Delayed deliveries can claim the same queued chunk. The winning worker receives a fresh fence.
        var leaseUntil = now.AddMinutes(3);
        var claimed = await db.ReportJobs.FromSqlInterpolated($"""
            UPDATE "ReportJobs" SET "State" = 'running', "Dispatch" = "Dispatch" + 1, "DueAt" = {leaseUntil},
                "Attempts" = "Attempts" + 1
            WHERE "OrganisationId" = {delivery.OrganisationId} AND "Id" = {delivery.JobId}
              AND "Chunk" = {delivery.Chunk} AND "State" = 'queued' AND "Dispatch" >= {delivery.Dispatch} AND "Attempts" < 8
            RETURNING *
            """).AsNoTracking().ToArrayAsync(ct);
        return claimed.SingleOrDefault();
    }

    public Task<ReportBatch> ComputeAsync(ReportJob job, TimeZoneInfo zone, CancellationToken ct) =>
        PostgresDailyMovementRepository.BatchAsync(db, job.OrganisationId, zone, job.Date, job.SourceRevision,
            job.LastInstant, job.LastJournal, ct);

    public async Task<bool> ResumeAsync(Guid org, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.ReportJobs.Where(x => x.OrganisationId == org && x.Id == id && x.State == "failed")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, "queued")
                .SetProperty(x => x.Attempts, 0).SetProperty(x => x.Failure, (string?)null)
                .SetProperty(x => x.DueAt, now), ct) == 1;

    public async Task<bool> ApplyAsync(ReportDelivery delivery, ReportBatch batch, DateTimeOffset now, CancellationToken ct)
    {
        var org = await db.Organisations.AsNoTracking().SingleAsync(x => x.Id == delivery.OrganisationId, ct);
        await using var tx = await store.BeginWriteAsync(org.ClerkOrganisationId, ct);
        var jobs = await db.ReportJobs.FromSqlInterpolated($"""
            SELECT * FROM "ReportJobs" WHERE "OrganisationId" = {org.Id} AND "Id" = {delivery.JobId} FOR UPDATE
            """).ToArrayAsync(ct);
        var job = jobs.SingleOrDefault();
        if (job is null || job.State != "running" || job.Chunk != delivery.Chunk || job.Dispatch != delivery.Dispatch
            || job.DueAt <= clock.GetUtcNow())
            return false;
        if (!await store.IsActiveAsync(org.Id, org.ClerkOrganisationId, ct))
        {
            job.State = "failed";
            job.Failure = "organisation_disabled";
            await tx.CommitAsync(ct);
            return false;
        }
        var existing = await reports.FindAsync(org.Id, job.Date, job.SourceRevision, null, ct);
        if (existing?.SourceRevision == job.SourceRevision)
        {
            job.PublicationId = existing.Id;
            job.CleanupPending = existing.Id != job.Id;
            job.State = "completed";
        }
        else
        {
            if (batch.Rows.Sum(x => x.BookDebit) != batch.Rows.Sum(x => x.BookCredit))
                throw new InvalidOperationException("Unbalanced daily report chunk.");
            var ids = batch.Rows.Select(x => x.AccountId).ToArray();
            var prior = await db.ReportSubtotals.Where(x => x.OrganisationId == org.Id && x.JobId == job.Id
                && ids.Contains(x.AccountId)).ToDictionaryAsync(x => x.AccountId, ct);
            foreach (var row in batch.Rows)
            {
                if (!prior.TryGetValue(row.AccountId, out var subtotal))
                {
                    subtotal = new ReportSubtotal { OrganisationId = org.Id, JobId = job.Id, AccountId = row.AccountId, Currency = row.Currency };
                    db.ReportSubtotals.Add(subtotal);
                }
                subtotal.NativeDebit += row.NativeDebit;
                subtotal.NativeCredit += row.NativeCredit;
                subtotal.BookDebit += row.BookDebit;
                subtotal.BookCredit += row.BookCredit;
            }
            job.LastInstant = batch.LastInstant;
            job.LastJournal = batch.LastJournal;
            job.Chunk++;
            job.Attempts = 0;
            job.DueAt = now;
            job.State = "queued";
            if (batch.LastJournal is null)
            {
                var report = new DailyMovementReport
                {
                    Id = job.Id, OrganisationId = org.Id, Date = job.Date, SourceRevision = job.SourceRevision,
                    SourceRecordedAt = await reports.RecordedAtAsync(org.Id, job.SourceRevision, ct),
                    PublishedAt = now, TimeZone = org.TimeZone, BaseCurrency = org.BaseCurrency
                };
                reports.Publish(report, []);
                job.PublicationId = report.Id;
                job.State = "completed";
            }
        }
        if (job.State == "completed")
        {
            db.AuditEvents.Add(new AuditEvent { OrganisationId = org.Id, ActorId = job.Actor, Action = "reportJob.completed",
                TargetId = job.Id.ToString(), RecordedAt = now });
        }
        await tx.CommitAsync(ct);
        return job.State == "queued";
    }
}
