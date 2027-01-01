using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

public sealed record HistoricalPostingReceipt(Guid Id, long SourceRevision, Guid GroupId, Guid[] Journals);

internal static class JournalEndpoints
{
    public static void MapJournalEndpoints(this IEndpointRouteBuilder routes)
    {
        var root = routes.MapGroup("/v1/organisations/{organisationId:guid}").WithTags("Journals");
        Describe<HistoricalPostingReceipt>(root.MapPost("/correction-jobs/groups", QueueGroupAsync),
            "QueueHistoricalGroup", AuthConstants.ClerkAdmin, 202);
        Describe<HistoricalPostingReceipt>(root.MapPost("/correction-jobs/groups/{id:guid}/journals", QueueAppendAsync),
            "QueueHistoricalAppend", AuthConstants.ClerkAdmin, 202);
        Describe<JournalGroupReceipt>(root.MapPost("/groups", CreateAsync), "CreateJournalGroup", AuthConstants.FinancialWrite, 201);
        Describe<JournalGroupReceipt>(root.MapPost("/groups/{id:guid}/journals", AppendAsync), "AppendJournal", AuthConstants.FinancialWrite, 201);
        Describe<JournalGroupPage>(root.MapGet("/groups", ListAsync), "ListJournalGroups", AuthConstants.FinancialRead);
        Describe<JournalGroupResponse>(root.MapGet("/groups/{id:guid}", GetGroupAsync), "GetJournalGroup", AuthConstants.FinancialRead);
        Describe<JournalPostingResponse>(root.MapGet("/journals/{id:guid}", GetJournalAsync), "GetJournal", AuthConstants.FinancialRead);
    }

    private static Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        IJournalRepository repository, CancellationToken ct, Guid? after = null, long? revision = null, int limit = 50,
        string? reference = null, string? order = null, string? search = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (order is not (null or "newest" or "oldest"))
                return Invalid("order", "Use newest or oldest.");
            if (after.HasValue && !revision.HasValue)
                return Invalid("revision", "Supply the revision returned by the first page.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            try
            {
                reference = JournalInput.Text(reference, 128, "reference");
                search = JournalInput.Text(search, 512, "search");
            }
            catch (JournalProblem problem) { return problem.Result; }
            var rows = await repository.ListGroupsAsync(organisationId, selected, reference, search, order, after, limit + 1, ct);
            if (rows is null)
                return Invalid("after", "Use a cursor from the same journal groups and revision.");
            return Results.Ok(new JournalGroupPage(selected, rows.Take(limit).ToArray(),
                rows.Length > limit ? rows[limit - 1].Id : null));
        }, ct);

    private static Task<IResult> GetGroupAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, IJournalRepository repository, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var group = await repository.FindGroupAsync(organisationId, id, ct);
            if (group is null || group.Revision > selected)
                return Results.NotFound();
            var journals = await repository.GroupJournalIdsAsync(organisationId, id, selected, ct);
            return Results.Ok(new JournalGroupResponse(id, group.Reference, group.Description,
                group.Source, group.ExternalId, journals));
        }, ct);

    private static Task<IResult> GetJournalAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, IJournalRepository repository, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var publication = await repository.ReadAsync(organisationId, id, selected, ct);
            if (publication is null)
                return Results.NotFound();
            var (journal, version, valuation, entries) = publication;
            var input = JsonSerializer.Deserialize<JournalInput>(version.Facts, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Invalid persisted journal facts.");
            var facts = new JournalFactsResponse(input.WalletId, Money(input.Amount), input.CategoryId,
                input.BaseValue is { } value ? Money(value) : null,
                input.Rate?.ToString("0.############", CultureInfo.InvariantCulture), input.StatementReference,
                input.Fees.Select(x => new JournalFeeRequest(x.CategoryId, Money(x.Amount), x.StatementReference)).ToArray(),
                input.DestinationWalletId, input.DestinationAmount is { } received ? Money(received) : null,
                input.RefundOf, input.FeeIndex, input.Notes);
            return Results.Ok(new JournalPostingResponse(id, journal.GroupId, journal.Sequence, valuation.Revision!.Value, version.Revision,
                version.EffectiveAt, version.Kind, journal.Source, journal.ExternalId, facts,
                entries.Select(x => new JournalEntryResponse(x.AccountId, x.Ordinal,
                    x.Currency, Money(x.Native), Money(x.Book), Money(x.Economic), x.RatePointId ?? x.ProposedRateId, x.StatementReference)).ToArray()));
        }, ct);

    private static async Task<IResult> QueueAppendAsync(Guid organisationId, Guid id, ClaimsPrincipal user, JournalRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IJournalRepository repository,
        CorrectionReplay history, ICorrectionJobRepository jobs, ICorrectionWorker worker, CancellationToken ct)
    {
        try
        {
            var input = JournalInput.Parse(request, null);
            return await QueueAsync(organisationId, user, key, ledger, repository, history, jobs, worker,
                new { id, input }, id, [input], null, ct);
        }
        catch (JournalProblem problem) { return problem.Result; }
    }

    private static async Task<IResult> AppendAsync(Guid organisationId, Guid id, ClaimsPrincipal user, JournalRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger,
        IJournalRepository repository, IPostingRepository posting, CorrectionReplay history, CancellationToken ct,
        bool replay = false)
    {
        try
        {
            var input = JournalInput.Parse(request, null);
            if (replay)
                return await ledger.WriteAsync(organisationId, user, key, "journal.inserted", new { id, input },
                    (org, revision, _) => history.PrepareInsertionAsync(org, revision, id, [input], ct, append: true),
                    (cmd, insertion) =>
                    {
                        if (insertion.Prepared.Error is { } error) return Task.FromResult(error);
                        var group = insertion.ExistingGroup!;
                        var resolved = insertion.Appended!;
                        return PublishAsync(repository, posting, cmd, group.Reference, group.Description, group.Source, null,
                            [resolved], resolved.ExternalId is null ? [] : [(resolved.Source, resolved.ExternalId)],
                            ct, group, (history, id, insertion));
                    }, ct);
            return await ledger.WriteAsync(organisationId, user, key, "journal.appended", new { id, input }, async cmd =>
            {
                var group = await repository.FindGroupAsync(organisationId, id, ct);
                if (group is null)
                    return Results.NotFound();
                var resolved = input with { Source = input.Source ?? group.Source };
                if (input.RefundOf is { } original)
                {
                    var category = await RefundCategoryAsync(repository, posting, organisationId, cmd.Revision, id, original, input, ct);
                    if (category is null)
                        return Results.NotFound();
                    resolved = resolved with { CategoryId = category };
                }
                HashSet<(string? Source, string? ExternalId)> identities = [];
                if (resolved.ExternalId is not null)
                {
                    if (resolved.Source is null)
                        return Invalid("source", "Supply a source for external identifiers.");
                    identities.Add((resolved.Source, resolved.ExternalId));
                }
                return await PublishAsync(repository, posting, cmd, group.Reference, group.Description, group.Source, null,
                    [resolved], identities, ct, group);
            }, ct);
        }
        catch (JournalProblem problem)
        {
            return problem.Result;
        }
    }

    internal static async Task<Guid?> RefundCategoryAsync(IJournalRepository repository, IPostingRepository posting, Guid org, long revision, Guid groupId,
        Guid original, JournalInput input, CancellationToken ct)
    {
        var version = await repository.OriginalAsync(org, groupId, original, revision, ct);
        if (version is null)
            return null;
        if (version.EffectiveAt > input.EffectiveAt || version.Kind == "void")
            throw JournalProblem.Invalid("refundOf", "Select an active journal preceding this refund.");
        var facts = JsonSerializer.Deserialize<JournalInput>(version.Facts, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Invalid original journal facts.");
        var (category, limit) = input.Kind switch
        {
            "customerRefund" when version.Kind == "collection" => (facts.CategoryId!.Value, facts.Amount),
            "providerRefund" when version.Kind == "expense" => (facts.CategoryId!.Value, facts.Amount),
            "feeRecovery" when input.FeeIndex is { } index && index < facts.Fees.Length =>
                (facts.Fees[index].CategoryId, facts.Fees[index].Amount),
            _ => throw JournalProblem.Invalid("refundOf", "Select the matching original event or fee.")
        };
        var wallets = await posting.AccountsAsync(org, [facts.WalletId, input.WalletId], ct);
        if (!wallets.TryGetValue(input.WalletId, out var wallet))
            return null;
        if (wallet.Currency != wallets[facts.WalletId].Currency)
            throw JournalProblem.Invalid("walletId", "Refund in the original transaction currency.");
        var refunded = await repository.RefundedAsync(org, original, input.FeeIndex, revision, ct);
        if (input.Amount > limit - refunded)
            throw JournalProblem.Conflict("refund_exceeds_original", "Amount exceeds the remaining refundable quantity.", "amount");
        return category;
    }

    private static Task<IResult> QueueGroupAsync(Guid organisationId, ClaimsPrincipal user, CreateJournalGroupRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IJournalRepository repository,
        IPostingRepository posting, CorrectionReplay history, ICorrectionJobRepository jobs, ICorrectionWorker worker, CancellationToken ct) =>
        SubmitGroupAsync(organisationId, user, request, key, ledger, repository, posting, history, ct, true, (jobs, worker));

    private static Task<IResult> CreateAsync(Guid organisationId, ClaimsPrincipal user, CreateJournalGroupRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger,
        IJournalRepository repository, IPostingRepository posting, CorrectionReplay history, CancellationToken ct,
        bool replay = false) =>
        SubmitGroupAsync(organisationId, user, request, key, ledger, repository, posting, history, ct, replay, null);

    private static async Task<IResult> SubmitGroupAsync(Guid organisationId, ClaimsPrincipal user, CreateJournalGroupRequest request,
        string key, LedgerAdministration ledger, IJournalRepository repository, IPostingRepository posting,
        CorrectionReplay history, CancellationToken ct, bool replay, (ICorrectionJobRepository Jobs, ICorrectionWorker Worker)? background)
    {
        try
        {
            if (request.Journals is not { Length: >= 1 and <= 50 })
                return Invalid("journals", "Supply 1 to 50 events.");
            var reference = JournalInput.Text(request.Reference, 128, "reference")
                ?? throw JournalProblem.Invalid("reference", "Supply a group reference.");
            var description = JournalInput.Text(request.Description, 512, "description");
            var source = JournalInput.Text(request.Source, 128, "source");
            var externalId = JournalInput.Text(request.ExternalId, 128, "externalId");
            if (source is null && externalId is not null)
                return Invalid("source", "Supply a source for external identifiers.");
            var identities = new HashSet<(string? Source, string? ExternalId)>();
            var events = request.Journals.Select((x, i) =>
            {
                try
                {
                    if (x is null)
                        throw JournalProblem.Invalid(null, "Supply an event object.");
                    var input = JournalInput.Parse(x, source);
                    if (input.RefundOf.HasValue)
                        throw JournalProblem.Invalid("refundOf", "Append a refund to its original group.");
                    if (input.ExternalId is not null)
                    {
                        if (input.Source is null)
                            throw JournalProblem.Invalid("source", "Supply a source for external identifiers.");
                        if (!identities.Add((input.Source, input.ExternalId)))
                            throw JournalProblem.Invalid("externalId", "Use each external event identifier only once per source.");
                    }
                    return input;
                }
                catch (JournalProblem problem)
                {
                    throw problem.At(i);
                }
            }).ToArray();
            var payload = new { reference, description, source, externalId, events };
            if (background is { } dispatch)
                return await QueueAsync(organisationId, user, key, ledger, repository, history, dispatch.Jobs, dispatch.Worker,
                    payload, Guid.CreateVersion7(), events, new(reference, request.Journals, description, source, externalId), ct);
            if (replay)
            {
                var groupId = Guid.CreateVersion7();
                return await ledger.WriteAsync(organisationId, user, key, "journalGroup.inserted", payload,
                    (org, revision, _) => history.PrepareInsertionAsync(org, revision, groupId, events, ct),
                    (cmd, insertion) => PublishAsync(repository, posting, cmd, reference, description, source, externalId,
                        events, identities, ct, historical: (history, groupId, insertion)), ct);
            }
            return await ledger.WriteAsync(organisationId, user, key, "journalGroup.created", payload,
                cmd => PublishAsync(repository, posting, cmd, reference, description, source, externalId, events, identities, ct), ct);
        }
        catch (JournalProblem problem)
        {
            return problem.Result;
        }
    }

    private static async Task<IResult> QueueAsync(Guid org, ClaimsPrincipal user, string key, LedgerAdministration ledger,
        IJournalRepository repository, CorrectionReplay history, ICorrectionJobRepository jobs, ICorrectionWorker worker,
        object payload, Guid groupId, JournalInput[] inputs, CreateJournalGroupRequest? group, CancellationToken ct)
    {
        Guid? created = null;
        var result = await ledger.WriteAsync(org, user, key, group is null ? "journal.queued" : "journalGroup.queued", payload,
            (organisation, revision, _) => worker.Enabled
                ? history.PrepareInsertionAsync(organisation, revision, groupId, inputs, ct, append: group is null, background: true)
                : Task.FromResult(new CorrectionReplay.Insertion(new(null, CorrectionEndpoints.Unavailable()), [])),
            async (cmd, insertion) =>
            {
                if (insertion.Prepared.Error is { } error) return error;
                var progress = insertion.Progress!;
                if (group?.ExternalId is { } externalId && await repository.GroupExistsAsync(org, group.Source!, externalId, ct))
                    return Conflict("external_id_exists", "This source already used the group identifier.");
                var identified = insertion.Journals.Where(x => x.ExternalId is not null).ToArray();
                if (identified.Length > 0)
                {
                    var existing = await repository.ExistingAsync(org, identified.Select(x => x.Source).Distinct().ToArray(),
                        identified.Select(x => x.ExternalId).Distinct().ToArray(), ct);
                    if (identified.Any(x => existing.Contains((x.Source, x.ExternalId))))
                        return Conflict("external_id_exists", "This source already used the journal identifier.");
                }
                if (group is not null)
                    progress.NewGroup = new JournalGroup
                    {
                        OrganisationId = org, Id = groupId, Revision = cmd.Revision + 1, Source = group.Source,
                        Reference = group.Reference, Description = group.Description, ExternalId = group.ExternalId
                    };
                var job = new CorrectionJob
                {
                    OrganisationId = org, Id = Guid.CreateVersion7(), Actor = cmd.Actor, SourceRevision = cmd.Revision,
                    CreatedAt = cmd.RecordedAt, DueAt = cmd.RecordedAt, Progress = JsonSerializer.Serialize(progress, JsonSerializerOptions.Web)
                };
                jobs.Add(job);
                created = job.Id;
                return cmd.Accept(job.Id, new HistoricalPostingReceipt(job.Id, cmd.Revision, groupId,
                    insertion.Journals.Select(x => x.Id).ToArray()), 202, location: $"/v1/organisations/{org}/correction-jobs/{job.Id}");
            }, ct);
        if (created.HasValue) await worker.DispatchAsync(org, created.Value, ct);
        return result;
    }

    private static async Task<IResult> PublishAsync(IJournalRepository repository, IPostingRepository posting, LedgerCommand cmd, string reference,
        string? description, string? source, string? externalId, JournalInput[] events,
        HashSet<(string? Source, string? ExternalId)> identities,
        CancellationToken ct, JournalGroup? existingGroup = null,
        (CorrectionReplay Replay, Guid GroupId, CorrectionReplay.Insertion Insertion)? historical = null)
    {
        var orgId = cmd.Organisation.Id;
        var future = Array.FindIndex(events, x => x.EffectiveAt > cmd.RecordedAt);
        if (future >= 0)
            throw JournalProblem.Invalid("effectiveAt", "Do not post future-effective events.").At(existingGroup is null ? future : null);
        if (externalId is not null && await repository.GroupExistsAsync(orgId, source!, externalId, ct))
            return Conflict("external_id_exists", "This source already used one of the external identifiers.");
        if (identities.Count != 0)
        {
            var sources = identities.Select(x => x.Source).Distinct().ToArray();
            var externalIds = identities.Select(x => x.ExternalId).Distinct().ToArray();
            var existing = await repository.ExistingAsync(orgId, sources, externalIds, ct);
            var duplicate = Array.FindIndex(events, x => existing.Contains((x.Source, x.ExternalId)));
            if (duplicate >= 0)
                throw JournalProblem.Conflict("external_id_exists", "This source already used the external identifier.",
                    "externalId").At(existingGroup is null ? duplicate : null);
        }

        if (historical is { } prepared)
        {
            if (prepared.Insertion.Prepared.Error is { } error) return error;
            var plan = prepared.Insertion.Prepared.Plan!;
            if (existingGroup is null) repository.AddGroup(new JournalGroup
            {
                Id = prepared.GroupId, OrganisationId = orgId, Revision = cmd.Revision + 1,
                Reference = reference, Description = description, Source = source, ExternalId = externalId
            });
            foreach (var item in prepared.Insertion.Journals) repository.AddJournal(item);
            await prepared.Replay.StageAsync(cmd, plan, ct);
            var targetId = existingGroup is null ? prepared.GroupId : prepared.Insertion.Journals.Single().Id;
            var route = existingGroup is null ? $"groups/{targetId}" : $"journals/{targetId}";
            return cmd.Accept(targetId,
                new JournalGroupReceipt(prepared.GroupId, cmd.Revision + 1, prepared.Insertion.Journals.Select(x => x.Id).ToArray()),
                201, plan.Changed, plan.Start, $"/v1/organisations/{orgId}/{route}");
        }

        var ids = events.SelectMany(x => x.Fees.Select(f => f.CategoryId).Append(x.WalletId)
            .Concat(x.CategoryId is { } category ? [category] : Array.Empty<Guid>())
            .Concat(x.DestinationWalletId is { } destination ? [destination] : Array.Empty<Guid>())).Distinct().ToArray();
        var accounts = await posting.AccountsAsync(orgId, ids, ct);
        if (accounts.Count != ids.Length)
            return Results.NotFound();
        var system = await posting.SystemAccountsAsync(orgId, ct);
        var revision = cmd.Revision + 1;
        var group = existingGroup ?? new JournalGroup
        {
            OrganisationId = orgId, Revision = revision, Reference = reference,
            Description = description, Source = source, ExternalId = externalId
        };
        if (existingGroup is null)
            repository.AddGroup(group);
        var sequence = await repository.LastSequenceAsync(orgId, ct);
        var journals = new List<Guid>(events.Length);
        var changed = new HashSet<Guid> { group.Id };
        for (var index = 0; index < events.Length; index++)
        {
            var input = events[index];
            var wallet = accounts[input.WalletId];
            var calc = await CalculateAsync(posting, orgId, cmd.Revision, cmd.Organisation.BaseCurrency,
                input, wallet, accounts, system, existingGroup is null ? index : null, ct);
            var journal = new LedgerJournal
            {
                OrganisationId = orgId, GroupId = group.Id, Sequence = ++sequence,
                Source = input.Source, ExternalId = input.ExternalId
            };
            var version = new JournalVersion
            {
                OrganisationId = orgId, JournalId = journal.Id, Revision = revision,
                RefundOf = input.RefundOf, FeeIndex = input.FeeIndex, RefundAmount = input.RefundOf.HasValue ? input.Amount : null,
                EffectiveAt = input.EffectiveAt, Kind = input.Kind, Facts = JsonSerializer.Serialize(input, JsonSerializerOptions.Web)
            };
            var valuation = new JournalValuation { OrganisationId = orgId, VersionId = version.Id, Revision = revision };
            repository.Append(journal, version, valuation, calc.Lines.Select((x, i) => new JournalEntry
            {
                OrganisationId = orgId, ValuationId = valuation.Id, Ordinal = i + 1, AccountId = x.AccountId,
                Currency = x.Currency, Native = x.Native, Book = x.Book, Economic = x.Economic,
                RatePointId = x.RatePointId, StatementReference = x.StatementReference
            }).ToArray());
            wallet.SetPosition(calc.Position, input.EffectiveAt);
            posting.SavePosition(wallet);
            if (input.DestinationWalletId is { } target)
            {
                accounts[target].SetPosition(calc.DestinationPosition
                    ?? throw new InvalidOperationException("The transfer did not return a destination position."), input.EffectiveAt);
                posting.SavePosition(accounts[target]);
            }
            journals.Add(journal.Id);
            changed.Add(journal.Id);
            changed.Add(wallet.Id);
            changed.UnionWith(calc.Lines.Select(x => x.AccountId));
        }
        var location = existingGroup is null ? $"groups/{group.Id}" : $"journals/{journals[0]}";
        return cmd.Accept(existingGroup is null ? group.Id : journals[0],
            new JournalGroupReceipt(group.Id, revision, journals.ToArray()), 201,
            changed.ToArray(), events.Min(x => x.EffectiveAt), $"/v1/organisations/{orgId}/{location}");
    }

    internal static async Task<JournalCalculator> CalculateAsync(IPostingRepository posting, Guid org, long revision,
        string baseCurrency, JournalInput input,
        LedgerAccount wallet, Dictionary<Guid, LedgerAccount> accounts, Dictionary<string, Guid> system, int? index, CancellationToken ct,
        CorrectionReplay.ScheduleChange? schedule = null)
    {
        try
        {
            var currency = ValidateWallet(wallet, input.EffectiveAt, "walletId");
            var destination = input.DestinationWalletId is { } target ? accounts[target] : null;
            if (destination is not null)
            {
                var receiving = ValidateWallet(destination, input.EffectiveAt, "destinationWalletId");
                if ((input.Kind == "transfer") != (receiving == currency))
                    throw JournalProblem.Invalid("destinationWalletId", "Use transfer for the same currency and exchange for different currencies.");
            }
            // Linked refunds use the verified original category even if it has since been archived.
            if (input.RefundOf is null && input.CategoryId is { } category)
            {
                var classification = input.Kind switch
                {
                    "collection" => "income",
                    "funding" when accounts[category].Classification == "equity" => "equity",
                    "funding" or "repayment" => "liability",
                    _ => "expense"
                };
                ValidateCategory(accounts[category], classification, "categoryId");
            }
            for (var i = 0; i < input.Fees.Length; i++)
                ValidateCategory(accounts[input.Fees[i].CategoryId], "expense", $"fees[{i}].categoryId");
            var (rate, ratePoint) = input.Kind == "exchange"
                ? (input.Rate ?? 1m, (Guid?)null)
                : await ResolveQuoteAsync(posting, org, revision, input, wallet, currency, baseCurrency, schedule, ct);
            var position = new WalletPosition(wallet.Native!.Value, wallet.Book!.Value);
            var calc = new JournalCalculator(wallet.Id, currency, baseCurrency, position, system, rate, ratePoint);
            calc.Post(input, destination is null ? null : (destination.Id, destination.Currency!,
                new WalletPosition(destination.Native!.Value, destination.Book!.Value)));
            if (calc.Lines.Count == 0)
                throw JournalProblem.Invalid("amount", "The event has no wallet movement or representable base amount.");
            if (calc.Lines.Sum(x => x.Book) != 0 || calc.Lines.Sum(x => x.Economic) != 0)
                throw new InvalidOperationException("The posting calculator returned an imbalanced journal.");
            return calc;
        }
        catch (JournalProblem problem)
        {
            throw problem.At(index);
        }
        catch (OverflowException)
        {
            throw JournalProblem.Invalid("amount", "The resulting money amount exceeds the supported range.").At(index);
        }
    }

    internal static string ValidateWallet(LedgerAccount wallet, DateTimeOffset? effectiveAt, string field)
    {
        if (wallet.Kind != "wallet" || wallet.Currency is not { } currency)
            throw JournalProblem.Invalid(field, "Use a wallet account.");
        if (wallet.Archived)
            throw JournalProblem.Conflict("account_archived", "Restore the wallet before posting.", field);
        if (effectiveAt.HasValue && wallet.LastEffectiveAt > effectiveAt)
            throw JournalProblem.Conflict("replay_required", "Posting before existing wallet activity requires historical replay.", "effectiveAt");
        return currency;
    }

    internal static void ValidateCategory(LedgerAccount account, string classification, string field)
    {
        if (account.Kind != "category" || account.Classification != classification || account.Code.StartsWith("SYS-", StringComparison.Ordinal))
            throw JournalProblem.Invalid(field, $"Use a non-system {classification} category.");
        if (account.Archived)
            throw JournalProblem.Conflict("account_archived", "Restore the category before posting.", field);
    }

    private static async Task<(decimal Rate, Guid? Point)> ResolveQuoteAsync(IPostingRepository posting, Guid org, long revision, JournalInput input,
        LedgerAccount wallet, string currency, string baseCurrency, CorrectionReplay.ScheduleChange? schedule, CancellationToken ct)
    {
        if (input.Kind is "openingFunds" or "openingDebt")
        {
            if (wallet.LastEffectiveAt.HasValue)
                throw JournalProblem.Conflict("opening_not_first", "Only the first wallet event can be an opening balance.");
            if (currency != baseCurrency && input.BaseValue is null)
                throw JournalProblem.Invalid("baseValue", "Supply the opening book value for a foreign wallet.");
            if (currency == baseCurrency && input.BaseValue is { } value && value != input.Amount)
                throw JournalProblem.Invalid("baseValue", "A base-currency opening must use the native amount.");
            return (1m, null);
        }
        if (currency == baseCurrency)
        {
            if (input.Rate is { } rate && rate != 1m)
                throw JournalProblem.Invalid("rate", "A base-currency event has a rate of one.");
            return (1m, null);
        }
        if (input.Rate is { } dealRate)
            return (dealRate, null);
        if (input.Kind == "transfer" && input.Fees.Length == 0 && wallet.Native >= input.Amount)
            return (1m, null);
        var quote = schedule is not null && schedule.Point.Currency == currency && input.EffectiveAt >= schedule.Point.EffectiveFrom
            && (!schedule.Until.HasValue || input.EffectiveAt < schedule.Until)
                ? schedule.Effective : await posting.QuoteAsync(org, revision, currency, input.EffectiveAt, ct);
        if (quote?.Rate is not { } scheduled)
            throw JournalProblem.Conflict("missing_rate", "No applicable exchange rate.");
        return (scheduled, quote.Id);
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);
}
