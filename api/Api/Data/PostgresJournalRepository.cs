using Api.Ledger;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

internal sealed class PostgresJournalRepository(AlizepDbContext db) : IJournalRepository
{
    public async Task<JournalGroupItem[]?> ListGroupsAsync(Guid org, long revision, string? reference, Guid? after,
        int take, CancellationToken ct)
    {
        var query = db.JournalGroups.AsNoTracking().Where(x => x.OrganisationId == org && x.Revision <= revision);
        if (reference is not null)
            query = query.Where(x => x.Reference == reference);
        if (after is { } cursor)
        {
            if (!await query.AnyAsync(x => x.Id == cursor, ct))
                return null;
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }
        return await query.OrderBy(x => x.Id).Take(take)
            .Select(x => new JournalGroupItem(x.Id, x.Reference, x.Description)).ToArrayAsync(ct);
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
