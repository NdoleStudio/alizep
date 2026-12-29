using Api.Reporting;
using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresStatementRepository(AlizepDbContext db) : IStatementRepository
{
    public async Task<WalletPosition> PositionAtAsync(Guid org, Guid wallet, long revision, DateTimeOffset at, CancellationToken ct)
    {
        var versions = db.JournalVersions.Where(x => x.OrganisationId == org && x.Revision <= revision);
        var valuations = db.JournalValuations.Where(x => x.OrganisationId == org && x.Revision <= revision);
        var entries =
            from entry in db.JournalEntries
            join valuation in valuations on entry.ValuationId equals valuation.Id
            join version in versions on valuation.VersionId equals version.Id
            where entry.OrganisationId == org && entry.AccountId == wallet && version.EffectiveAt <= at
                && version.Kind != "void"
                && !versions.Any(n => n.JournalId == version.JournalId && n.Revision > version.Revision)
                && !valuations.Any(n => n.VersionId == version.Id && n.Revision > valuation.Revision)
            select entry;
        var sums = await entries.GroupBy(x => x.AccountId)
            .Select(g => new { Native = g.Sum(x => x.Native), Book = g.Sum(x => x.Book) }).SingleOrDefaultAsync(ct);
        return sums is null ? default : new WalletPosition(sums.Native, sums.Book);
    }

    public async Task<StatementSlice?> ReadAsync(Guid org, Guid account, long revision, DateTimeOffset from, DateTimeOffset until,
        Guid? afterJournal, int? afterOrdinal, int take, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            WITH active AS (
                SELECT j."Id" AS "JournalId", v."EffectiveAt", j."Sequence", e."Ordinal", g."Reference",
                       e."StatementReference", e."Native", e."Book"
                FROM "JournalEntries" e
                JOIN "JournalValuations" a ON a."OrganisationId" = e."OrganisationId" AND a."Id" = e."ValuationId"
                JOIN "JournalVersions" v ON v."OrganisationId" = a."OrganisationId" AND v."Id" = a."VersionId"
                JOIN "Journals" j ON j."OrganisationId" = v."OrganisationId" AND j."Id" = v."JournalId"
                JOIN "JournalGroups" g ON g."OrganisationId" = j."OrganisationId" AND g."Id" = j."GroupId"
                WHERE e."OrganisationId" = {org} AND e."AccountId" = {account}
                  AND v."EffectiveAt" < {until} AND v."Kind" <> 'void'
                  AND v."Revision" <= {revision} AND a."Revision" <= {revision}
                  AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                      AND n."JournalId" = j."Id" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
                  AND NOT EXISTS (SELECT 1 FROM "JournalValuations" n WHERE n."OrganisationId" = {org}
                      AND n."VersionId" = v."Id" AND n."Revision" > a."Revision" AND n."Revision" <= {revision})
            ), totals AS (
                SELECT coalesce(sum("Native") FILTER (WHERE "EffectiveAt" < {from}), 0) AS "OpeningNative",
                       coalesce(sum("Book") FILTER (WHERE "EffectiveAt" < {from}), 0) AS "OpeningBook",
                       coalesce(sum("Native"), 0) AS "ClosingNative", coalesce(sum("Book"), 0) AS "ClosingBook"
                FROM active
            ), movements AS (
                SELECT *, sum("Native") OVER ordered AS "NativeChange", sum("Book") OVER ordered AS "BookChange"
                FROM active WHERE "EffectiveAt" >= {from}
                WINDOW ordered AS (ORDER BY "EffectiveAt", "Sequence", "Ordinal" ROWS UNBOUNDED PRECEDING)
            ), boundary AS (
                SELECT "EffectiveAt", "Sequence", "Ordinal" FROM movements
                WHERE "JournalId" = {afterJournal}::uuid AND "Ordinal" = {afterOrdinal}::int
            )
            SELECT totals.*, page.*
            FROM totals LEFT JOIN LATERAL (
                SELECT * FROM movements
                WHERE {afterJournal}::uuid IS NULL OR ("EffectiveAt", "Sequence", "Ordinal") > (SELECT * FROM boundary)
                ORDER BY "EffectiveAt", "Sequence", "Ordinal" LIMIT {take}
            ) page ON true
            WHERE {afterJournal}::uuid IS NULL OR EXISTS (SELECT 1 FROM boundary)
            ORDER BY page."EffectiveAt", page."Sequence", page."Ordinal"
            """).ToArrayAsync(ct);
        if (rows.Length == 0)
            return null;
        var totals = rows[0];
        var lines = rows.Where(x => x.JournalId.HasValue).Select(x => new StatementLine(x.JournalId!.Value,
            x.EffectiveAt!.Value, x.Sequence!.Value, x.Ordinal!.Value, x.Reference!, x.StatementReference,
            x.Native!.Value, x.Book!.Value, totals.OpeningNative + x.NativeChange!.Value,
            totals.OpeningBook + x.BookChange!.Value)).ToArray();
        return new StatementSlice(totals.OpeningNative, totals.OpeningBook, totals.ClosingNative, totals.ClosingBook, lines);
    }

    private sealed record Row(decimal OpeningNative, decimal OpeningBook, decimal ClosingNative, decimal ClosingBook,
        Guid? JournalId, DateTimeOffset? EffectiveAt, long? Sequence, int? Ordinal, string? Reference,
        string? StatementReference, decimal? Native, decimal? Book, decimal? NativeChange, decimal? BookChange);
}
