using System.Text.Json;
using Api.Data;

namespace Api.Ledger;

internal sealed class CorrectionReplay(ILedgerStore store, IJournalRepository journals, IPostingRepository posting,
    IReplayRepository history, TimeProvider clock, IRateRepository rates)
{
    internal sealed record Change(long ExpectedVersion, JournalInput? Replacement);
    internal sealed record Position(WalletPosition Value, DateTimeOffset? Last);
    internal sealed record Plan(DateTimeOffset Start, JournalVersion[] Versions, List<(JournalValuation, JournalEntry[])> Valuations,
        Dictionary<Guid, Position> Positions, Guid[] Changed, RateImpact? Impact);
    internal sealed record Preparation(Plan? Plan, IResult? Error);
    internal sealed record Seed(DateTimeOffset Start, HashSet<Guid> Wallets, Dictionary<Guid, JournalVersion> Versions,
        Dictionary<Guid, HashSet<Guid>> OriginalAccounts, HashSet<Guid> Changed, HashSet<Guid> Evaluated,
        Dictionary<Guid, PublishedJournal> Originals, Dictionary<Guid, JournalInput?> Replacements);
    internal sealed record Insertion(Preparation Prepared, LedgerJournal[] Journals,
        JournalGroup? ExistingGroup = null, JournalInput? Appended = null, ReplayProgress? Progress = null);
    private sealed class MissingReference : Exception;

    public async Task<Insertion> PrepareInsertionAsync(Organisation org, long revision, Guid groupId,
        JournalInput[] inputs, CancellationToken ct, bool append = false, bool background = false)
    {
        await using var snapshot = await store.BeginSnapshotAsync(ct);
        try
        {
            if (await store.RevisionAsync(org.Id, ct) != revision)
                return new(new(null, LedgerAdministration.Stale()), []);
            JournalGroup? group = null;
            var evaluated = new HashSet<Guid>();
            if (append)
            {
                group = await journals.FindGroupAsync(org.Id, groupId, ct) ?? throw new MissingReference();
                var input = inputs.Single();
                input = input with { Source = input.Source ?? group.Source };
                if (input.ExternalId is not null && input.Source is null)
                    throw JournalProblem.Invalid("source", "Supply a source for external identifiers.");
                if (input.RefundOf is { } original)
                {
                    var category = await JournalEndpoints.RefundCategoryAsync(journals, posting, org.Id, revision,
                        groupId, original, input, ct) ?? throw new MissingReference();
                    input = input with { CategoryId = category };
                    evaluated.Add(original);
                    evaluated.UnionWith((await history.RefundsAsync(org.Id, revision, original, ct)).Select(x => x.JournalId));
                }
                inputs = [input];
            }
            var wallets = inputs.SelectMany(Wallets).ToHashSet();
            var accounts = await posting.AccountsAsync(org.Id, wallets.ToArray(), ct);
            if (accounts.Count != wallets.Count) throw new MissingReference();
            var sequence = await journals.LastSequenceAsync(org.Id, ct);
            var added = new List<LedgerJournal>();
            var versions = new Dictionary<Guid, JournalVersion>();
            foreach (var input in inputs)
            {
                try
                {
                    if (input.EffectiveAt > clock.GetUtcNow())
                        throw JournalProblem.Invalid("effectiveAt", "Do not post future-effective events.");
                    // Check roles now; ordering is validated against the reconstructed positions.
                    JournalEndpoints.ValidateWallet(accounts[input.WalletId], null, "walletId");
                    if (input.DestinationWalletId is { } destination)
                        JournalEndpoints.ValidateWallet(accounts[destination], null, "destinationWalletId");
                }
                catch (JournalProblem error)
                {
                    throw error.At(append ? null : added.Count);
                }
                var journal = new LedgerJournal
                {
                    OrganisationId = org.Id, GroupId = groupId, Sequence = ++sequence,
                    Source = input.Source, ExternalId = input.ExternalId
                };
                added.Add(journal);
                versions.Add(journal.Id, new JournalVersion
                {
                    OrganisationId = org.Id, JournalId = journal.Id, Revision = revision + 1,
                    EffectiveAt = input.EffectiveAt, Kind = input.Kind,
                    RefundOf = input.RefundOf, FeeIndex = input.FeeIndex, RefundAmount = input.RefundOf.HasValue ? input.Amount : null,
                    Facts = JsonSerializer.Serialize(input, JsonSerializerOptions.Web)
                });
            }
            evaluated.UnionWith(versions.Keys);
            if (!background && evaluated.Count > 1000)
                throw JournalProblem.Conflict("replay_requires_background", "Too many linked events.");
            var allowed = versions.Keys.ToDictionary(id => id, _ => new HashSet<Guid>());
            if (append && inputs[0].RefundOf.HasValue)
                allowed[added[0].Id].Add(inputs[0].CategoryId!.Value);
            if (background)
            {
                var progress = new ReplayProgress(inputs.Min(x => x.EffectiveAt), versions, allowed,
                    added.ToDictionary(x => x.Id, x => x.Sequence), wallets, [groupId]) { Insertions = added.ToArray() };
                return new(new(null, null), progress.Insertions, group, append ? inputs[0] : null, progress);
            }
            var plan = await RecalculateAsync(org, revision, inputs.Min(x => x.EffectiveAt),
                wallets, versions, allowed, [groupId], evaluated, null, ct,
                added.Select((journal, index) => (journal, index)).ToDictionary(x => x.journal.Id,
                    x => (x.journal.Sequence, append ? (int?)null : x.index)));
            return new(new(plan, null), added.ToArray(), group, append ? inputs[0] : null);
        }
        catch (MissingReference)
        {
            return new(new(null, Results.NotFound()), []);
        }
        catch (JournalProblem error)
        {
            return new(new(null, error.Result), []);
        }
    }

    public async Task<Preparation> PrepareAsync(Organisation org, long revision, Dictionary<Guid, Change> changes,
        string reason, CancellationToken ct)
    {
        await using var snapshot = await store.BeginSnapshotAsync(ct);
        try
        {
            if (await store.RevisionAsync(org.Id, ct) != revision)
                return new(null, LedgerAdministration.Stale());
            return new(await BuildAsync(org, revision, changes, reason, ct), null);
        }
        catch (MissingReference)
        {
            return new(null, Results.NotFound());
        }
        catch (JournalProblem error)
        {
            // Preserve receipt-first handling if another writer completed this command during preparation.
            return new(null, error.Result);
        }
    }

    private async Task<Seed> SeedAsync(Organisation org, long revision, Dictionary<Guid, Change> changes,
        string reason, CancellationToken ct)
    {
        var versions = new Dictionary<Guid, JournalVersion>();
        var originalAccounts = new Dictionary<Guid, HashSet<Guid>>();
        var wallets = new HashSet<Guid>();
        var changed = new HashSet<Guid>();
        var start = DateTimeOffset.MaxValue;
        var originals = new Dictionary<Guid, PublishedJournal>();
        var replacements = new Dictionary<Guid, JournalInput?>();
        foreach (var (id, change) in changes)
        {
            var original = await journals.ReadAsync(org.Id, id, revision, ct)
                ?? throw new MissingReference();
            var version = original.Version;
            originals.Add(id, original);
            if (version.Revision != change.ExpectedVersion)
                throw JournalProblem.Conflict("stale_version", "The journal has been replaced. Refresh and try again.");
            var prior = Parse(version.Facts);
            originalAccounts.Add(id, original.Entries.Select(x => x.AccountId).Concat(Wallets(prior))
                .Concat(prior.Fees.Select(x => x.CategoryId)).Append(prior.CategoryId ?? Guid.Empty).ToHashSet());
            var replacement = change.Replacement;
            if (replacement is not null)
            {
                if (replacement.EffectiveAt > clock.GetUtcNow())
                    throw JournalProblem.Invalid("effectiveAt", "Do not post future-effective events.");
                if (replacement.RefundOf != prior.RefundOf || replacement.FeeIndex != prior.FeeIndex
                    || prior.RefundOf.HasValue && replacement.Kind != prior.Kind)
                    throw JournalProblem.Invalid("refundOf", "Corrections cannot redirect a refund to a different source.");
                if (replacement.Source is not null && replacement.Source != original.Journal.Source ||
                    replacement.ExternalId is not null && replacement.ExternalId != original.Journal.ExternalId)
                    throw JournalProblem.Invalid("externalId", "Corrections cannot change provider identity.");
                replacement = replacement with { Source = original.Journal.Source, ExternalId = original.Journal.ExternalId };
                wallets.UnionWith(Wallets(replacement));
            }
            replacements.Add(id, replacement);
            wallets.UnionWith(Wallets(prior));
            changed.UnionWith(original.Entries.Select(x => x.AccountId));
            var effective = replacement?.EffectiveAt ?? version.EffectiveAt;
            if (version.EffectiveAt < start) start = version.EffectiveAt;
            if (effective < start) start = effective;
        }

        var evaluated = new HashSet<Guid>(changes.Keys);
        await ValidateLinksAsync(org.Id, revision, originals, replacements, evaluated, ct);
        foreach (var (id, replacement) in replacements)
        {
            var version = originals[id].Version;
            versions.Add(id, new JournalVersion
            {
                OrganisationId = org.Id, JournalId = id, Revision = revision + 1, SupersedesId = version.Id,
                Reason = reason, Kind = replacement?.Kind ?? "void", EffectiveAt = replacement?.EffectiveAt ?? version.EffectiveAt,
                RefundOf = replacement?.RefundOf, FeeIndex = replacement?.FeeIndex,
                RefundAmount = replacement?.RefundOf is null ? null : replacement.Amount,
                Facts = replacement is null ? "{}" : JsonSerializer.Serialize(replacement, JsonSerializerOptions.Web)
            });
        }

        return new(start, wallets, versions, originalAccounts, changed, evaluated, originals, replacements);
    }

    public async Task<(ReplayProgress? Progress, IResult? Error)> PrepareJobAsync(Organisation org, long revision,
        Dictionary<Guid, Change> changes, string reason, CancellationToken ct)
    {
        await using var snapshot = await store.BeginSnapshotAsync(ct);
        try
        {
            if (await store.RevisionAsync(org.Id, ct) != revision) return (null, LedgerAdministration.Stale());
            var seed = await SeedAsync(org, revision, changes, reason, ct);
            return (new ReplayProgress(seed.Start, seed.Versions, seed.OriginalAccounts,
                seed.Originals.ToDictionary(x => x.Key, x => x.Value.Journal.Sequence), seed.Wallets, seed.Changed), null);
        }
        catch (MissingReference) { return (null, Results.NotFound()); }
        catch (JournalProblem error) { return (null, error.Result); }
    }

    private async Task<Plan> BuildAsync(Organisation org, long revision, Dictionary<Guid, Change> changes,
        string reason, CancellationToken ct)
    {
        var (start, wallets, versions, originalAccounts, changed, evaluated, originals, replacements) =
            await SeedAsync(org, revision, changes, reason, ct);
        var reclassified = await ReclassifyAsync(org.Id, start, originals, replacements, versions, ct);
        if (reclassified is not null) return reclassified;
        Guid? opening = null;
        if (replacements.Count == 1 && replacements.Single() is { Key: var openingId, Value: { } revisedOpening } &&
            revisedOpening.Kind is "openingFunds" or "openingDebt")
        {
            var originalOpening = Parse(originals[openingId].Version.Facts);
            if (originalOpening.Kind == revisedOpening.Kind && originalOpening.WalletId == revisedOpening.WalletId &&
                originalOpening.Amount == revisedOpening.Amount && originalOpening.EffectiveAt == revisedOpening.EffectiveAt)
                opening = openingId;
        }
        return await RecalculateAsync(org, revision, start, wallets, versions, originalAccounts, changed, evaluated, null, ct,
            openingJournal: opening);
    }

    private async Task<Plan?> ReclassifyAsync(Guid org, DateTimeOffset start,
        Dictionary<Guid, PublishedJournal> originals, Dictionary<Guid, JournalInput?> replacements,
        Dictionary<Guid, JournalVersion> versions, CancellationToken ct)
    {
        // Only the principal category may change. If it also identifies a fee, use full replay
        // rather than guessing which of the original lines belongs to the principal.
        var moves = new Dictionary<Guid, (Guid From, Guid To, string Classification)>();
        foreach (var (id, replacement) in replacements)
        {
            var prior = Parse(originals[id].Version.Facts);
            if (replacement?.CategoryId is not { } target || prior.CategoryId is not { } source || source == target ||
                prior.Kind is not ("collection" or "expense" or "customerRefund" or "providerRefund") ||
                prior.Fees.Any(x => x.CategoryId == source) || !prior.Fees.SequenceEqual(replacement.Fees) ||
                prior with { CategoryId = target, Fees = replacement.Fees } != replacement)
                return null;
            moves.Add(id, (source, target, prior.Kind is "collection" or "customerRefund" ? "income" : "expense"));
        }
        var ids = moves.Values.Select(x => x.To).Distinct().ToArray();
        var accounts = await posting.AccountsAsync(org, ids, ct);
        if (accounts.Count != ids.Length) throw new MissingReference();
        // Full replay permits archived references already used by the original journal.
        if (accounts.Values.Any(x => x.Archived)) return null;
        var changed = new HashSet<Guid>();
        var valuations = new List<(JournalValuation, JournalEntry[])>();
        foreach (var (id, move) in moves)
        {
            JournalEndpoints.ValidateCategory(accounts[move.To], move.Classification, "categoryId");
            var version = versions[id];
            var original = originals[id];
            var valuation = new JournalValuation
            {
                OrganisationId = org, VersionId = version.Id, Revision = version.Revision,
                PolicyVersion = original.Valuation.PolicyVersion
            };
            var entries = original.Entries.Select(line => new JournalEntry
            {
                OrganisationId = org, ValuationId = valuation.Id, Ordinal = line.Ordinal,
                AccountId = line.AccountId == move.From ? move.To : line.AccountId,
                Currency = line.Currency, Native = line.Native, Book = line.Book, Economic = line.Economic,
                RatePointId = line.RatePointId ?? line.ProposedRateId, StatementReference = line.StatementReference
            }).ToArray();
            valuations.Add((valuation, entries));
            changed.UnionWith([id, move.From, move.To]);
        }
        return new(start, versions.Values.ToArray(), valuations, [], changed.ToArray(), null);
    }

    internal sealed record ScheduleChange(RatePoint Point, DateTimeOffset? Until, RatePoint? Effective);

    public async Task<Preparation> PrepareRateAsync(Organisation org, long revision, RatePoint point, DateTimeOffset? until,
        CancellationToken ct)
    {
        await using var snapshot = await store.BeginSnapshotAsync(ct);
        if (await store.RevisionAsync(org.Id, ct) != revision)
            return new(null, LedgerAdministration.Stale());
        var seeds = await rates.DependenciesAsync(org.Id, revision, point.Currency, point.EffectiveFrom, until, 1001, ct);
        if (seeds.Length == 0) return new(null, null);
        if (seeds.Length > 1000)
            return new(null, LedgerAdministration.Conflict("replay_requires_background", "Too many affected journals."));
        var effective = point.Rate.HasValue ? point : point.EffectiveFrom == DateTimeOffset.MinValue ? null
            : await rates.QuoteAsync(org.Id, revision, point.Currency, point.EffectiveFrom.AddTicks(-10), ct);
        if (effective is null)
            return new(null, LedgerAdministration.Conflict("missing_rate", "Retirement leaves a posted event without a quote."));
        try
        {
            var wallets = seeds.SelectMany(x => Wallets(Parse(x.Facts))).ToHashSet();
            return new(await RecalculateAsync(org, revision, seeds.Min(x => x.EffectiveAt), wallets, [], [], [],
                seeds.Select(x => x.JournalId).ToHashSet(), new(point, until, effective), ct), null);
        }
        catch (JournalProblem error)
        {
            return new(null, error.Result);
        }
    }

    private async Task<Plan> RecalculateAsync(Organisation org, long revision, DateTimeOffset start, HashSet<Guid> wallets,
        Dictionary<Guid, JournalVersion> versions, Dictionary<Guid, HashSet<Guid>> originalAccounts, HashSet<Guid> changed,
        HashSet<Guid> evaluated, ScheduleChange? schedule, CancellationToken ct,
        Dictionary<Guid, (long Sequence, int? Index)>? insertions = null, Guid? openingJournal = null)
    {
        var events = new Dictionary<Guid, ReplayEvent>();
        var scanned = new HashSet<Guid>();
        ReplayLine[]? depletedLines = null;
        while (wallets.Count > scanned.Count)
        {
            var frontier = wallets.Except(scanned).ToArray();
            scanned.UnionWith(frontier);
            var candidates = await history.AffectedAsync(org.Id, revision, start, frontier, 1001, ct);
            if (openingJournal.HasValue && scanned.Count == 1 && candidates.FirstOrDefault()?.JournalId == openingJournal)
            {
                var boundary = await DepletionBoundaryAsync(org.Id, revision, frontier[0], candidates, ct);
                if (boundary is { } end)
                {
                    candidates = candidates[..end.Length];
                    depletedLines = end.Lines;
                }
            }
            foreach (var item in candidates)
            {
                if (!events.TryAdd(item.JournalId, item)) continue;
                if (evaluated.Add(item.JournalId) && evaluated.Count > 1000)
                    throw JournalProblem.Conflict("replay_requires_background", "The affected history exceeds the synchronous replay limit.");
                wallets.UnionWith(Wallets(Parse(item.Facts)));
            }
        }
        var previousLines = depletedLines ?? await history.PreviousLinesAsync(org.Id, revision, events.Values.Select(x => x.VersionId).ToArray(), ct);
        var priorByVersion = previousLines.ToLookup(x => x.VersionId);
        var suffix = previousLines.GroupBy(x => x.AccountId)
            .ToDictionary(g => g.Key, g => new ReplayMovement(g.Key, g.Sum(x => x.Native), g.Sum(x => x.Book)));
        changed.UnionWith(suffix.Keys);
        foreach (var (id, version) in versions)
        {
            if (insertions is not null)
            {
                events.Add(id, new ReplayEvent(id, version.Id, version.Revision, insertions[id].Sequence,
                    version.EffectiveAt, version.Kind, version.Facts));
                continue;
            }
            if (!events.TryGetValue(id, out var previous))
                throw new InvalidOperationException("The journal is absent from its wallet history.");
            changed.Add(id);
            if (version.Kind == "void")
                events.Remove(id);
            else
                events[id] = previous with { VersionId = version.Id, EffectiveAt = version.EffectiveAt,
                    Facts = version.Facts, Kind = version.Kind, Version = version.Revision };
        }
        var ordered = events.Values.OrderBy(x => x.EffectiveAt).ThenBy(x => x.Sequence)
            .Select(x => (Event: x, Input: Parse(x.Facts))).ToArray();
        var ids = new HashSet<Guid>(wallets);
        if (schedule is not null) ids.UnionWith(suffix.Keys);
        foreach (var (_, input) in ordered)
        {
            if (input.CategoryId is { } category) ids.Add(category);
            ids.UnionWith(input.Fees.Select(x => x.CategoryId));
        }
        var chart = await posting.AccountsAsync(org.Id, ids.ToArray(), ct);
        if (chart.Count != ids.Count)
            throw new MissingReference();
        var archived = chart.Values.Where(x => x.Archived).Select(x => x.Id).ToHashSet();
        // Use detached calculation inputs so replay never changes archive state or tracked balances.
        var accounts = chart.Values.ToDictionary(x => x.Id, x => new LedgerAccount
        {
            OrganisationId = org.Id, Id = x.Id, Code = x.Code, Name = x.Name, Kind = x.Kind,
            Classification = x.Classification, Currency = x.Currency, Role = x.Role, ParentId = x.ParentId
        });
        var system = await posting.SystemAccountsAsync(org.Id, ct);
        if (schedule is not null)
        {
            var missing = system.Values.Except(chart.Keys).ToArray();
            if (missing.Length > 0)
                foreach (var pair in await posting.AccountsAsync(org.Id, missing, ct))
                    chart.Add(pair.Key, pair.Value);
        }
        var priorActivity = await history.LastBeforeAsync(org.Id, revision, wallets.ToArray(), start, ct);
        foreach (var wallet in wallets)
        {
            if (accounts[wallet].Kind != "wallet")
                throw JournalProblem.Invalid("walletId", "Use a wallet account.");
            // Both operands come from the same snapshot, so no full-history prefix scan is needed.
            var prior = suffix.GetValueOrDefault(wallet);
            var opening = depletedLines is not null ? default : new WalletPosition(chart[wallet].Native!.Value - (prior?.Native ?? 0m),
                chart[wallet].Book!.Value - (prior?.Book ?? 0m));
            accounts[wallet].RestorePosition(opening, priorActivity[wallet]);
        }
        var valuations = new List<(JournalValuation, JournalEntry[])>();
        foreach (var (item, input) in ordered)
        {
            if (originalAccounts.TryGetValue(item.JournalId, out var allowed))
            {
                var used = Wallets(input).Concat(input.Fees.Select(x => x.CategoryId)).Append(input.CategoryId ?? Guid.Empty);
                if (used.Any(x => archived.Contains(x) && !allowed.Contains(x)))
                    throw JournalProblem.Conflict("account_archived", "Restore the new account before using it.");
            }
            var wallet = accounts[input.WalletId];
            int? requestIndex = insertions is not null && insertions.TryGetValue(item.JournalId, out var inserted)
                ? inserted.Index : null;
            var calc = await JournalEndpoints.CalculateAsync(posting, org.Id, revision, org.BaseCurrency, input,
                wallet, accounts, system, requestIndex, ct, schedule);
            wallet.SetPosition(calc.Position, input.EffectiveAt);
            if (input.DestinationWalletId is { } target)
                accounts[target].SetPosition(calc.DestinationPosition!.Value, input.EffectiveAt);
            var valuation = new JournalValuation { OrganisationId = org.Id, VersionId = item.VersionId, Revision = revision + 1 };
            var entries = calc.Lines.Select((x, i) => new JournalEntry
            {
                OrganisationId = org.Id, ValuationId = valuation.Id, Ordinal = i + 1, AccountId = x.AccountId,
                Currency = x.Currency, Native = x.Native, Book = x.Book, Economic = x.Economic,
                RatePointId = x.RatePointId, StatementReference = x.StatementReference
            }).ToArray();
            valuations.Add((valuation, entries));
            changed.Add(item.JournalId);
            changed.UnionWith(entries.Select(x => x.AccountId));
        }
        var positions = new Dictionary<Guid, Position>();
        foreach (var id in wallets)
        {
            var account = accounts[id];
            var value = new WalletPosition(account.Native!.Value, account.Book!.Value);
            if (depletedLines is not null)
            {
                if (value != default)
                    throw new InvalidOperationException("The corrected opening did not converge at the published boundary.");
                continue;
            }
            if (archived.Contains(id) && value != default)
                throw JournalProblem.Conflict("account_archived", "Restore the wallet before leaving a nonzero position.");
            positions.Add(id, new(value, account.LastEffectiveAt));
        }
        changed.UnionWith(wallets);
        var impact = schedule is null ? null : Impact(chart, suffix, valuations, positions);
        // Count and preview every evaluated event before reusing unchanged published valuations.
        valuations.RemoveAll(pair => priorByVersion[pair.Item1.VersionId].SequenceEqual(
            pair.Item2.Select(entry => new ReplayLine(pair.Item1.VersionId, pair.Item1.PolicyVersion,
                entry.Ordinal, entry.AccountId, entry.Currency, entry.Native, entry.Book, entry.Economic,
                entry.RatePointId, entry.StatementReference))));
        return new(start, versions.Values.ToArray(), valuations, positions, changed.ToArray(), impact);
    }

    private async Task<(int Length, ReplayLine[] Lines)?> DepletionBoundaryAsync(Guid org, long revision, Guid wallet,
        ReplayEvent[] candidates, CancellationToken ct)
    {
        // A single opening basis change cannot propagate past exact depletion unless a
        // transfer or exchange has already carried its cost into a different wallet.
        decimal native = 0, book = 0;
        var prefix = new List<ReplayLine>();
        var length = 0;
        foreach (var batch in candidates.Take(1000).Chunk(64))
        {
            var lines = (await history.PreviousLinesAsync(org, revision, batch.Select(x => x.VersionId).ToArray(), ct))
                .ToLookup(x => x.VersionId);
            foreach (var item in batch)
            {
                if (item.Kind is "transfer" or "exchange") return null;
                length++;
                foreach (var line in lines[item.VersionId])
                {
                    prefix.Add(line);
                    if (line.AccountId != wallet) continue;
                    native += line.Native;
                    book += line.Book;
                }
                if (native == 0 && book == 0) return (length, prefix.ToArray());
            }
        }
        return null;
    }

    private static RateImpact Impact(Dictionary<Guid, LedgerAccount> chart, Dictionary<Guid, ReplayMovement> before,
        List<(JournalValuation, JournalEntry[])> valuations, Dictionary<Guid, Position> positions)
    {
        static string Format(decimal amount) => amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        var delta = before.ToDictionary(x => x.Key, x => -x.Value.Book);
        foreach (var entry in valuations.SelectMany(x => x.Item2))
            delta[entry.AccountId] = delta.GetValueOrDefault(entry.AccountId) + entry.Book;
        decimal operating = 0, fx = 0;
        foreach (var (id, amount) in delta)
        {
            var account = chart[id];
            if (account.Role is "realisedFxGain" or "realisedFxLoss") fx -= amount;
            else if (account.Classification is "income" or "expense") operating -= amount;
        }
        var changes = positions.OrderBy(x => x.Key).Select(x => new RateWalletChange(x.Key, chart[x.Key].Currency!,
            Format(x.Value.Value.Native - chart[x.Key].Native!.Value), Format(x.Value.Value.Book - chart[x.Key].Book!.Value))).ToArray();
        return new(valuations.Count, Format(operating), Format(fx), changes);
    }

    private async Task ValidateLinksAsync(Guid org, long revision, Dictionary<Guid, PublishedJournal> originals,
        Dictionary<Guid, JournalInput?> replacements, HashSet<Guid> evaluated, CancellationToken ct)
    {
        foreach (var sourceId in originals.Values.Select(x => x.Version.RefundOf ?? x.Journal.Id).Distinct())
        {
            var links = await history.RefundsAsync(org, revision, sourceId, ct);
            if (links.Length == 0) continue;
            var original = originals.GetValueOrDefault(sourceId) ?? await journals.ReadAsync(org, sourceId, revision, ct)
                ?? throw new MissingReference();
            if (evaluated.Add(sourceId) && evaluated.Count > 1000)
                throw JournalProblem.Conflict("replay_requires_background", "Too many linked events.");
            evaluated.UnionWith(links.Select(x => x.JournalId));
            if (evaluated.Count > 1000)
                throw JournalProblem.Conflict("replay_requires_background", "Too many linked events.");
            var source = replacements.TryGetValue(sourceId, out var replacement) ? replacement : Parse(original.Version.Facts);
            var refunded = new Dictionary<int, decimal>();
            var proposed = links.Select(link => (Link: link, Refund: replacements.TryGetValue(link.JournalId, out var updated)
                ? updated : Parse(link.Facts))).ToArray();
            var walletIds = proposed.Where(x => x.Refund is not null).Select(x => x.Refund!.WalletId)
                .Concat(source is null ? Array.Empty<Guid>() : [source.WalletId]).Distinct().ToArray();
            var wallets = await posting.AccountsAsync(org, walletIds, ct);
            foreach (var (link, refund) in proposed)
            {
                if (refund is null) continue;
                if (source is null || source.EffectiveAt > refund.EffectiveAt ||
                    source.EffectiveAt == refund.EffectiveAt && original.Journal.Sequence >= link.Sequence)
                    throw LinkConflict();
                var (category, maximum) = refund.Kind switch
                {
                    "customerRefund" when source.Kind == "collection" => (source.CategoryId, source.Amount),
                    "providerRefund" when source.Kind == "expense" => (source.CategoryId, source.Amount),
                    "feeRecovery" when refund.FeeIndex is { } i && i < source.Fees.Length =>
                        (source.Fees[i].CategoryId, source.Fees[i].Amount),
                    _ => throw LinkConflict()
                };
                if (!wallets.TryGetValue(source.WalletId, out var from) || !wallets.TryGetValue(refund.WalletId, out var to))
                    throw new MissingReference();
                var index = refund.FeeIndex ?? -1;
                var total = refunded.GetValueOrDefault(index) + refund.Amount;
                if (replacements.ContainsKey(link.JournalId))
                    replacements[link.JournalId] = refund with { CategoryId = category };
                else if (category != refund.CategoryId)
                    throw LinkConflict();
                if (from.Currency != to.Currency || total > maximum)
                    throw LinkConflict();
                refunded[index] = total;
            }
        }
    }

    private static JournalProblem LinkConflict() => JournalProblem.Conflict("linked_refunds",
        "Correct linked refunds together with their original amounts, categories and dates.");

    public async Task<IResult> PublishAsync(LedgerCommand command, Preparation prepared, CancellationToken ct)
    {
        if (prepared.Error is not null) return prepared.Error;
        var plan = prepared.Plan!;
        await StageAsync(command, plan, ct);
        return command.Accept(command.Key, new CorrectionReceipt(command.Revision + 1,
            plan.Versions.Select(x => x.JournalId).ToArray()), changedIds: plan.Changed, effectiveFrom: plan.Start);
    }

    public async Task StageAsync(LedgerCommand command, Plan plan, CancellationToken ct)
    {
        var accounts = await posting.AccountsAsync(command.Organisation.Id, plan.Positions.Keys.ToArray(), ct);
        foreach (var (id, position) in plan.Positions)
        {
            accounts[id].RestorePosition(position.Value, position.Last);
            posting.SavePosition(accounts[id]);
        }
        foreach (var version in plan.Versions) history.AddVersion(version);
        foreach (var (valuation, entries) in plan.Valuations) history.AddValuation(valuation, entries);
    }

    private static JournalInput Parse(string facts) => JsonSerializer.Deserialize<JournalInput>(facts, JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException("Invalid journal facts.");

    private static IEnumerable<Guid> Wallets(JournalInput input)
    {
        yield return input.WalletId;
        if (input.DestinationWalletId is { } destination) yield return destination;
    }
}
