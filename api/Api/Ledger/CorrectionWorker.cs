using System.Text.Json;
using Api.Data;
using Api.Reporting;

namespace Api.Ledger;

public interface ICorrectionWorker
{
    bool Enabled { get; }
    Task DispatchAsync(Guid org, Guid id, CancellationToken ct);
    Task RecoverAsync(CancellationToken ct);
    Task ProcessAsync(ReportDelivery delivery, CancellationToken ct);
}

internal sealed class CorrectionWorker(ICorrectionJobRepository jobs, IOrganisationRepository organisations,
    IReplayRepository history, ILedgerStore store, IPostingRepository posting, IReportQueue queue,
    TimeProvider clock, IConfiguration configuration, ILogger<CorrectionWorker> logger) : ICorrectionWorker
{
    private const int BatchSize = 128;
    private const int OpeningBatchSize = 32;
    public bool Enabled => queue.Enabled && configuration.GetValue<bool>("ReportJobs:CorrectionsEnabled");

    public async Task DispatchAsync(Guid org, Guid id, CancellationToken ct)
    {
        if (!Enabled) return;
        var delivery = await jobs.ReserveAsync(org, id, clock.GetUtcNow(), ct);
        if (delivery is null) return;
        try { await queue.EnqueueAsync(delivery, ct); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            await jobs.RecordFailureAsync(delivery, ct);
            logger.LogWarning("Correction job {JobId} could not be enqueued; recovery will retry.", id);
        }
    }

    public async Task RecoverAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        foreach (var delivery in await jobs.DueAsync(clock.GetUtcNow(), ct))
            await DispatchAsync(delivery.OrganisationId, delivery.JobId, ct);
        await jobs.PruneAsync(ct);
    }

    public async Task ProcessAsync(ReportDelivery delivery, CancellationToken ct)
    {
        if (!Enabled) return;
        var job = await jobs.ClaimAsync(delivery, clock.GetUtcNow(), ct);
        if (job is null) return;
        ReplayChunk? chunk = null;
        string? failure = null;
        try
        {
            await using var snapshot = await store.BeginSnapshotAsync(ct);
            var org = await organisations.FindAsync(job.OrganisationId, ct);
            if (org is null || org.DisabledAt.HasValue) failure = "organisation_disabled";
            else if (await store.RevisionAsync(org.Id, ct) != job.SourceRevision) failure = "stale_revision";
            else chunk = await CalculateAsync(org, job, ct);
        }
        catch (JournalProblem error) { failure = error.Code; }
        catch (OverflowException) { failure = "valuation_overflow"; }
        if (await jobs.ApplyAsync(job, chunk, failure, ct))
            await DispatchAsync(job.OrganisationId, job.Id, ct);
    }

    private async Task<ReplayChunk> CalculateAsync(Organisation org, CorrectionJob job, CancellationToken ct)
    {
        var state = JsonSerializer.Deserialize<ReplayProgress>(job.Progress, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Missing correction progress.");
        // Persist large seed charts before advancing the journal cursor. Transfer-discovered
        // wallets still open at their exact (instant, sequence) boundary below.
        var pending = state.Wallets.Where(id => !state.Balances.ContainsKey(id)).Take(OpeningBatchSize + 1).ToArray();
        if (pending.Length > OpeningBatchSize)
        {
            var batch = pending[..OpeningBatchSize];
            var activity = await history.LastBeforeAsync(org.Id, job.SourceRevision, batch, state.Start, ct);
            foreach (var id in batch)
            {
                var position = await jobs.BeforeAsync(org.Id, id, job.SourceRevision, state.Start, 0, ct);
                state.Balances[id] = new ReplayBalance(position.Native, position.Book, activity[id]);
            }
            return new ReplayChunk(state, [], 0, false);
        }
        var candidates = await jobs.NextAsync(job, state, BatchSize + 1, ct);
        var direct = state.Versions.Values.Where(v => v.Kind != "void")
            .Select(v => new ReplayEvent(v.JournalId, v.Id, v.Revision, state.Sequences[v.JournalId], v.EffectiveAt, v.Kind, v.Facts))
            .Where(x => state.Last is null || x.EffectiveAt > state.Last ||
                x.EffectiveAt == state.Last && x.Sequence > state.LastSequence);
        var page = candidates.Concat(direct).OrderBy(x => x.EffectiveAt).ThenBy(x => x.Sequence).Take(BatchSize + 1).ToArray();
        var selected = new List<(ReplayEvent Event, JournalInput Input)>();
        var startingWallets = state.Wallets.ToHashSet();
        var accountIds = new HashSet<Guid>(startingWallets);
        var expanded = false;
        foreach (var item in page.Take(BatchSize))
        {
            var input = JsonSerializer.Deserialize<JournalInput>(item.Facts, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Missing journal facts.");
            selected.Add((item, input));
            if (input.CategoryId is { } category) accountIds.Add(category);
            accountIds.UnionWith(input.Fees.Select(x => x.CategoryId));
            expanded = state.Wallets.Add(input.WalletId);
            if (input.DestinationWalletId is { } destination) expanded |= state.Wallets.Add(destination);
            // Requery after the first connection: new wallet activity may precede the rest of this page.
            if (expanded) break;
        }
        accountIds.UnionWith(state.Wallets);
        var chart = await posting.AccountsAsync(org.Id, accountIds.ToArray(), ct);
        if (chart.Count != accountIds.Count) throw JournalProblem.Conflict("missing_account", "Missing account.");
        var system = await posting.SystemAccountsAsync(org.Id, ct);
        var accounts = chart.Values.ToDictionary(x => x.Id, x => new LedgerAccount
        {
            OrganisationId = org.Id, Id = x.Id, Code = x.Code, Name = x.Name, Kind = x.Kind,
            Classification = x.Classification, Currency = x.Currency, Role = x.Role, ParentId = x.ParentId
        });
        var newWallets = state.Wallets.Except(state.Balances.Keys).ToArray();
        var priorActivity = await history.LastBeforeAsync(org.Id, job.SourceRevision, newWallets, state.Start, ct);
        foreach (var id in state.Wallets)
        {
            if (accounts[id].Kind != "wallet") throw JournalProblem.Invalid("walletId", "Use a wallet.");
            if (state.Balances.TryGetValue(id, out var saved))
                accounts[id].RestorePosition(new WalletPosition(saved.Native, saved.Book), saved.Last);
            else
            {
                var edge = startingWallets.Contains(id) ? null : selected[^1].Event;
                var opening = await jobs.BeforeAsync(org.Id, id, job.SourceRevision, edge?.EffectiveAt ?? state.Start,
                    edge?.Sequence ?? 0, ct);
                accounts[id].RestorePosition(opening, priorActivity[id]);
            }
        }
        var prior = (await history.PreviousLinesAsync(org.Id, job.SourceRevision,
            selected.Select(x => x.Event.VersionId).ToArray(), ct)).ToLookup(x => x.VersionId);
        var staged = new List<ReplayPrice>();
        foreach (var (item, input) in selected)
        {
            var wallet = accounts[input.WalletId];
            if (state.Allowed.TryGetValue(item.JournalId, out var allowed))
            {
                var used = input.Fees.Select(x => x.CategoryId).Append(input.WalletId)
                    .Append(input.DestinationWalletId ?? Guid.Empty).Append(input.CategoryId ?? Guid.Empty);
                if (used.Any(id => id != Guid.Empty && chart[id].Archived && !allowed.Contains(id)))
                    throw JournalProblem.Conflict("account_archived", "Archived account.");
            }
            var calc = await JournalEndpoints.CalculateAsync(posting, org.Id, job.SourceRevision, org.BaseCurrency,
                input, wallet, accounts, system, null, ct, state.Schedule);
            wallet.SetPosition(calc.Position, input.EffectiveAt);
            if (input.DestinationWalletId is { } destination)
                accounts[destination].SetPosition(calc.DestinationPosition!.Value, input.EffectiveAt);
            var initial = state.Versions.ContainsKey(item.JournalId);
            var valuation = new JournalValuation
            {
                OrganisationId = org.Id, VersionId = item.VersionId,
                Revision = initial ? job.SourceRevision + 1 : null, BatchId = initial ? null : job.Id
            };
            var entries = calc.Lines.Select((line, i) => new JournalEntry
            {
                OrganisationId = org.Id, ValuationId = valuation.Id, Ordinal = i + 1, AccountId = line.AccountId,
                Currency = line.Currency, Native = line.Native, Book = line.Book, Economic = line.Economic,
                RatePointId = line.RatePointId == job.Id ? null : line.RatePointId,
                ProposedRateId = line.RatePointId == job.Id ? job.Id : null, StatementReference = line.StatementReference
            }).ToArray();
            if (initial) state.Initial.Add(new ReplayPrice(valuation, entries));
            else if (!prior[item.VersionId].SequenceEqual(entries.Select(x => new ReplayLine(item.VersionId,
                valuation.PolicyVersion, x.Ordinal, x.AccountId, x.Currency, x.Native, x.Book, x.Economic, x.RatePointId ?? x.ProposedRateId, x.StatementReference))))
                staged.Add(new ReplayPrice(valuation, entries));
            if (state.Schedule is not null)
            {
                foreach (var line in prior[item.VersionId]) Impact(line.AccountId, line.Book);
                foreach (var line in entries) Impact(line.AccountId, -line.Book);
            }
            state.Changed.UnionWith(entries.Select(x => x.AccountId));
            state.Changed.UnionWith(prior[item.VersionId].Select(x => x.AccountId));
            state.Last = item.EffectiveAt;
            state.LastSequence = item.Sequence;
        }
        var complete = !expanded && page.Length <= BatchSize;
        foreach (var id in state.Wallets)
        {
            var wallet = accounts[id];
            if (complete && chart[id].Archived && (wallet.Native != 0 || wallet.Book != 0))
                throw JournalProblem.Conflict("account_archived", "Archived wallet balance.");
            state.Balances[id] = new ReplayBalance(wallet.Native!.Value, wallet.Book!.Value, wallet.LastEffectiveAt);
        }
        if (complete && state.Preview is { } preview)
        {
            static string Format(decimal value) => value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            var changes = state.Balances.OrderBy(x => x.Key).Select(pair => new RateWalletChange(pair.Key,
                chart[pair.Key].Currency!, Format(pair.Value.Native - chart[pair.Key].Native!.Value),
                Format(pair.Value.Book - chart[pair.Key].Book!.Value))).ToArray();
            state.Preview = preview with { Impact = new RateImpact(job.Evaluated + selected.Count, Format(state.ProfitDelta),
                Format(state.FxDelta), changes) };
        }
        return new ReplayChunk(state, staged, selected.Count, complete);

        void Impact(Guid account, decimal delta)
        {
            if (account == system["realisedFxGain"] || account == system["realisedFxLoss"]) state.FxDelta += delta;
            else if (account == system["rounding"] || chart.TryGetValue(account, out var item) && item.Classification is "income" or "expense")
                state.ProfitDelta += delta;
        }
    }
}
