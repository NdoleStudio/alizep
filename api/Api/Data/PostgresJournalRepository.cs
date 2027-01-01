using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresJournalRepository(AlizepDbContext db) : IJournalRepository
{
    public async Task<JournalGroupItem[]?> ListGroupsAsync(Guid org, long revision, string? reference, string? search,
        string? order, Guid? after, int take, CancellationToken ct)
    {
        var query = db.JournalGroups.AsNoTracking().Where(x => x.OrganisationId == org && x.Revision <= revision);
        if (reference is not null)
            query = query.Where(x => x.Reference == reference);
        if (search is not null)
        {
            var matches = MatchingEntryGroups(org, revision, search);
            var notes = db.Database.SqlQuery<Guid>($"""
                SELECT j."GroupId" AS "Value" FROM "Journals" j
                JOIN "JournalVersions" v ON v."OrganisationId" = j."OrganisationId" AND v."JournalId" = j."Id"
                WHERE j."OrganisationId" = {org} AND v."Revision" <= {revision} AND v."Kind" <> 'void'
                  AND strpos(v."Facts"->>'notes', {search}) > 0
                  AND NOT EXISTS (SELECT 1 FROM "JournalVersions" n WHERE n."OrganisationId" = {org}
                    AND n."JournalId" = j."Id" AND n."Revision" > v."Revision" AND n."Revision" <= {revision})
                """);
            query = query.Where(g => g.Reference.Contains(search)
                || (g.Description != null && g.Description.Contains(search)) || matches.Contains(g.Id) || notes.Contains(g.Id));
        }
        if (order is not null)
        {
            // The first journal anchors the group even when a later append is backdated.
            var dated = from g in query
                        from date in (from j in db.Journals
                                      join v in History(org, revision) on j.Id equals v.JournalId
                                      where j.OrganisationId == org && j.GroupId == g.Id
                                      orderby j.Sequence, v.Revision descending
                                      select v.EffectiveAt).Take(1)
                        select new { g.Id, g.Reference, g.Description, Date = date };
            var newest = order == "newest";
            if (after is { } anchor)
            {
                var row = await dated.SingleOrDefaultAsync(x => x.Id == anchor, ct);
                if (row is null)
                    return null;
                dated = dated.Where(x => (newest ? x.Date < row.Date : x.Date > row.Date)
                    || (x.Date == row.Date && x.Id.CompareTo(anchor) > 0));
            }
            return await (newest ? dated.OrderByDescending(x => x.Date) : dated.OrderBy(x => x.Date))
                .ThenBy(x => x.Id).Take(take)
                .Select(x => new JournalGroupItem(x.Id, x.Reference, x.Description, x.Date)).ToArrayAsync(ct);
        }
        if (after is { } cursor)
        {
            if (!await query.AnyAsync(x => x.Id == cursor, ct))
                return null;
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }
        return await query.OrderBy(x => x.Id).Take(take)
            .Select(x => new JournalGroupItem(x.Id, x.Reference, x.Description, null)).ToArrayAsync(ct);
    }

    private IQueryable<Guid> MatchingEntryGroups(Guid org, long revision, string search)
    {
        Guid? accountId = Guid.TryParse(search, out var id) ? id : null;
        var versions = History(org, revision);
        var valuations = db.PublishedValuations.Where(x => x.OrganisationId == org && x.Revision <= revision);
        return from e in db.JournalEntries
               join a in db.LedgerAccounts on e.AccountId equals a.Id
               join p in valuations on e.ValuationId equals p.Id
               join v in versions on p.VersionId equals v.Id
               join j in db.Journals on v.JournalId equals j.Id
               where e.OrganisationId == org && a.OrganisationId == org && j.OrganisationId == org
                   && (a.Id == accountId || a.Name.Contains(search) || a.Code.Contains(search)
                       || (e.StatementReference ?? "").Contains(search))
                   && v.Kind != "void"
                   && !versions.Any(n => n.JournalId == v.JournalId && n.Revision > v.Revision)
                   && !valuations.Any(n => n.VersionId == v.Id && n.Revision > p.Revision)
               select j.GroupId;
    }

    public Task<JournalGroup?> FindGroupAsync(Guid org, Guid id, CancellationToken ct) =>
        db.JournalGroups.AsNoTracking().SingleOrDefaultAsync(x => x.OrganisationId == org && x.Id == id, ct);

    public Task<Guid[]> GroupJournalIdsAsync(Guid org, Guid groupId, long revision, CancellationToken ct) =>
        db.Journals.Where(x => x.OrganisationId == org && x.GroupId == groupId)
            .Where(x => History(org, revision).Any(v => v.JournalId == x.Id))
            .OrderBy(x => x.Sequence).Select(x => x.Id).ToArrayAsync(ct);

    private IQueryable<JournalVersion> History(Guid org, long revision) =>
        db.JournalVersions.AsNoTracking().Where(x => x.OrganisationId == org && x.Revision <= revision);

    public async Task<PublishedJournal?> ReadAsync(Guid org, Guid id, long revision, CancellationToken ct)
    {
        var version = await History(org, revision).Where(x => x.JournalId == id)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if (version is null || version.Kind == "void")
            return null;
        var journal = await db.Journals.AsNoTracking().SingleAsync(x => x.OrganisationId == org && x.Id == id, ct);
        var valuation = await db.PublishedValuations.Where(x => x.OrganisationId == org
                && x.VersionId == version.Id && x.Revision <= revision)
            .OrderByDescending(x => x.Revision).FirstAsync(ct);
        var entries = await db.JournalEntries.AsNoTracking().Where(x => x.OrganisationId == org && x.ValuationId == valuation.Id)
            .OrderBy(x => x.Ordinal).ToArrayAsync(ct);
        return new PublishedJournal(journal, version, valuation, entries);
    }

    public Task<JournalVersion?> OriginalAsync(Guid org, Guid groupId, Guid journalId, long revision, CancellationToken ct) =>
        History(org, revision).Where(x => x.JournalId == journalId && db.Journals.Any(j => j.OrganisationId == org
            && j.Id == x.JournalId && j.GroupId == groupId)).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);

    public async Task<decimal> RefundedAsync(Guid org, Guid original, int? feeIndex, long revision, CancellationToken ct)
    {
        var history = History(org, revision);
        return await history.Where(x => x.RefundOf == original && x.FeeIndex == feeIndex
            && !history.Any(newer => newer.JournalId == x.JournalId && newer.Revision > x.Revision))
            .SumAsync(x => x.RefundAmount, ct) ?? 0m;
    }

    public Task<bool> GroupExistsAsync(Guid org, string source, string externalId, CancellationToken ct) =>
        db.JournalGroups.AnyAsync(x => x.OrganisationId == org && x.Source == source && x.ExternalId == externalId, ct);

    public async Task<HashSet<(string? Source, string? ExternalId)>> ExistingAsync(Guid org, string?[] sources,
        string?[] externalIds, CancellationToken ct)
    {
        var candidates = await db.Journals.Where(x => x.OrganisationId == org
                && sources.Contains(x.Source) && externalIds.Contains(x.ExternalId))
            .Select(x => new { x.Source, x.ExternalId }).ToArrayAsync(ct);
        return candidates.Select(x => (x.Source, x.ExternalId)).ToHashSet();
    }

    public async Task<long> LastSequenceAsync(Guid org, CancellationToken ct) =>
        await db.Journals.Where(x => x.OrganisationId == org).MaxAsync(x => (long?)x.Sequence, ct) ?? 0;

    public void AddGroup(JournalGroup group) => db.JournalGroups.Add(group);
    public void AddJournal(LedgerJournal journal) => db.Journals.Add(journal);

    public void Append(LedgerJournal journal, JournalVersion version, JournalValuation valuation, JournalEntry[] entries)
    {
        AddJournal(journal);
        db.JournalVersions.Add(version);
        db.JournalValuations.Add(valuation);
        db.JournalEntries.AddRange(entries);
    }
}
