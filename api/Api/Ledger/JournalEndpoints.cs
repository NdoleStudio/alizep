using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Api.Data;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

internal static class JournalEndpoints
{
    public static void MapJournalEndpoints(this IEndpointRouteBuilder routes)
    {
        var root = routes.MapGroup("/v1/organisations/{organisationId:guid}").WithTags("Journals");
        Describe<JournalGroupReceipt>(root.MapPost("/groups", CreateAsync), "CreateJournalGroup", AuthConstants.FinancialWrite, 201);
        Describe<JournalGroupReceipt>(root.MapPost("/groups/{id:guid}/journals", AppendAsync), "AppendJournal", AuthConstants.FinancialWrite, 201);
        Describe<JournalGroupPage>(root.MapGet("/groups", ListAsync), "ListJournalGroups", AuthConstants.FinancialRead);
        Describe<JournalGroupResponse>(root.MapGet("/groups/{id:guid}", GetGroupAsync), "GetJournalGroup", AuthConstants.FinancialRead);
        Describe<JournalPostingResponse>(root.MapGet("/journals/{id:guid}", GetJournalAsync), "GetJournal", AuthConstants.FinancialRead);
    }

    private static Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct, Guid? after = null, long? revision = null, int limit = 50,
        string? reference = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (after.HasValue && !revision.HasValue)
                return Invalid("revision", "Supply the revision returned by the first page.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var query = db.JournalGroups.AsNoTracking().Where(x => x.OrganisationId == organisationId && x.Revision <= selected);
            if (reference is not null)
            {
                try { reference = JournalInput.Text(reference, 128, "reference"); }
                catch (JournalProblem problem) { return problem.Result; }
                query = query.Where(x => x.Reference == reference);
            }
            if (after is { } cursor)
            {
                if (!await query.AnyAsync(x => x.Id == cursor, ct))
                    return Invalid("after", "Use a cursor from the same journal groups and revision.");
                query = query.Where(x => x.Id.CompareTo(cursor) > 0);
            }
            var rows = await query.OrderBy(x => x.Id).Take(limit + 1)
                .Select(x => new JournalGroupItem(x.Id, x.Reference, x.Description)).ToArrayAsync(ct);
            return Results.Ok(new JournalGroupPage(selected, rows.Take(limit).ToArray(),
                rows.Length > limit ? rows[limit - 1].Id : null));
        }, ct);

    private static Task<IResult> GetGroupAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, AlizepDbContext db, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, _) =>
        {
            var group = await db.JournalGroups.FindAsync([organisationId, id], ct);
            if (group is null)
                return Results.NotFound();
            var journals = await db.Journals.Where(x => x.OrganisationId == organisationId && x.GroupId == id)
                .OrderBy(x => x.Sequence).Select(x => x.Id).ToArrayAsync(ct);
            return Results.Ok(new JournalGroupResponse(id, group.Reference, group.Description,
                group.Source, group.ExternalId, journals));
        }, ct);

    private static Task<IResult> GetJournalAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, AlizepDbContext db, CancellationToken ct, long? revision = null) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            var journal = await db.Journals.FindAsync([organisationId, id], ct);
            var version = await db.JournalVersions.Where(x => x.OrganisationId == organisationId
                    && x.JournalId == id && x.Revision <= selected)
                .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
            if (journal is null || version is null)
                return Results.NotFound();
            var valuation = await db.JournalValuations.Where(x => x.OrganisationId == organisationId
                    && x.VersionId == version.Id && x.Revision <= selected)
                .OrderByDescending(x => x.Revision).FirstAsync(ct);
            var entries = await db.JournalEntries.Where(x => x.OrganisationId == organisationId && x.ValuationId == valuation.Id)
                .OrderBy(x => x.Ordinal).ToArrayAsync(ct);
            var input = JsonSerializer.Deserialize<JournalInput>(version.Facts, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Invalid persisted journal facts.");
            var facts = new JournalFactsResponse(input.WalletId, Money(input.Amount), input.CategoryId,
                input.BaseValue is { } value ? Money(value) : null,
                input.Rate?.ToString("0.############", CultureInfo.InvariantCulture), input.StatementReference,
                input.Fees.Select(x => new JournalFeeRequest(x.CategoryId, Money(x.Amount), x.StatementReference)).ToArray(),
                input.DestinationWalletId, input.DestinationAmount is { } received ? Money(received) : null,
                input.RefundOf, input.FeeIndex);
            return Results.Ok(new JournalPostingResponse(id, journal.GroupId, journal.Sequence, valuation.Revision,
                version.EffectiveAt, version.Kind, journal.Source, journal.ExternalId, facts,
                entries.Select(x => new JournalEntryResponse(x.AccountId, x.Ordinal,
                    x.Currency, Money(x.Native), Money(x.Book), Money(x.Economic), x.RatePointId, x.StatementReference)).ToArray()));
        }, ct);

    private static async Task<IResult> AppendAsync(Guid organisationId, Guid id, ClaimsPrincipal user, JournalRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct)
    {
        try
        {
            var input = JournalInput.Parse(request, null);
            return await ledger.WriteAsync(organisationId, user, key, "journal.appended", new { id, input }, async cmd =>
            {
                var group = await db.JournalGroups.FindAsync([organisationId, id], ct);
                if (group is null)
                    return Results.NotFound();
                var resolved = input with { Source = input.Source ?? group.Source };
                if (input.RefundOf is { } original)
                {
                    var category = await RefundCategoryAsync(db, cmd, id, original, input, ct);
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
                return await PublishAsync(db, cmd, group.Reference, group.Description, group.Source, null,
                    [resolved], identities, ct, group);
            }, ct);
        }
        catch (JournalProblem problem)
        {
            return problem.Result;
        }
    }

    private static async Task<Guid?> RefundCategoryAsync(AlizepDbContext db, LedgerCommand cmd, Guid groupId,
        Guid original, JournalInput input, CancellationToken ct)
    {
        var org = cmd.Organisation.Id;
        if (!await db.Journals.AnyAsync(x => x.OrganisationId == org && x.Id == original && x.GroupId == groupId, ct))
            return null;
        var history = db.JournalVersions.AsNoTracking().Where(x => x.OrganisationId == org && x.Revision <= cmd.Revision);
        var version = await history.Where(x => x.JournalId == original).OrderByDescending(x => x.Revision).FirstAsync(ct);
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
        var currency = await db.LedgerAccounts.Where(x => x.OrganisationId == org && x.Id == facts.WalletId)
            .Select(x => x.Currency).SingleAsync(ct);
        var wallet = await db.LedgerAccounts.FindAsync([org, input.WalletId], ct);
        if (wallet is null)
            return null;
        if (wallet.Currency != currency)
            throw JournalProblem.Invalid("walletId", "Refund in the original transaction currency.");
        var refunded = await history.Where(x => x.RefundOf == original && x.FeeIndex == input.FeeIndex
            && !history.Any(newer => newer.JournalId == x.JournalId && newer.Revision > x.Revision))
            .SumAsync(x => x.RefundAmount, ct) ?? 0m;
        if (input.Amount > limit - refunded)
            throw JournalProblem.Conflict("refund_exceeds_original", "Amount exceeds the remaining refundable quantity.", "amount");
        return category;
    }

    private static async Task<IResult> CreateAsync(Guid organisationId, ClaimsPrincipal user, CreateJournalGroupRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct)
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
            return await ledger.WriteAsync(organisationId, user, key, "journalGroup.created",
                new { reference, description, source, externalId, events },
                cmd => PublishAsync(db, cmd, reference, description, source, externalId, events, identities, ct), ct);
        }
        catch (JournalProblem problem)
        {
            return problem.Result;
        }
    }

    private static async Task<IResult> PublishAsync(AlizepDbContext db, LedgerCommand cmd, string reference,
        string? description, string? source, string? externalId, JournalInput[] events,
        HashSet<(string? Source, string? ExternalId)> identities,
        CancellationToken ct, JournalGroup? existingGroup = null)
    {
        var orgId = cmd.Organisation.Id;
        var future = Array.FindIndex(events, x => x.EffectiveAt > cmd.RecordedAt);
        if (future >= 0)
            throw JournalProblem.Invalid("effectiveAt", "Do not post future-effective events.").At(existingGroup is null ? future : null);
        if (externalId is not null && await db.JournalGroups.AnyAsync(
                x => x.OrganisationId == orgId && x.Source == source && x.ExternalId == externalId, ct))
            return Conflict("external_id_exists", "This source already used one of the external identifiers.");
        if (identities.Count != 0)
        {
            var sources = identities.Select(x => x.Source).Distinct().ToArray();
            var externalIds = identities.Select(x => x.ExternalId).Distinct().ToArray();
            var candidates = await db.Journals.Where(x => x.OrganisationId == orgId
                    && sources.Contains(x.Source) && externalIds.Contains(x.ExternalId))
                .Select(x => new { x.Source, x.ExternalId }).ToArrayAsync(ct);
            var existing = candidates.Select(x => (x.Source, x.ExternalId)).ToHashSet();
            var duplicate = Array.FindIndex(events, x => existing.Contains((x.Source, x.ExternalId)));
            if (duplicate >= 0)
                throw JournalProblem.Conflict("external_id_exists", "This source already used the external identifier.",
                    "externalId").At(existingGroup is null ? duplicate : null);
        }

        var ids = events.SelectMany(x => x.Fees.Select(f => f.CategoryId).Append(x.WalletId)
            .Concat(x.CategoryId is { } category ? [category] : Array.Empty<Guid>())
            .Concat(x.DestinationWalletId is { } destination ? [destination] : Array.Empty<Guid>())).Distinct().ToArray();
        var accounts = await db.LedgerAccounts.Where(x => x.OrganisationId == orgId && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        if (accounts.Count != ids.Length)
            return Results.NotFound();
        var system = await db.LedgerAccounts.Where(x => x.OrganisationId == orgId && x.Code.StartsWith("SYS-"))
            .ToDictionaryAsync(x => x.Role!, x => x.Id, ct);
        var revision = cmd.Revision + 1;
        var group = existingGroup ?? new JournalGroup
        {
            OrganisationId = orgId, Revision = revision, Reference = reference,
            Description = description, Source = source, ExternalId = externalId
        };
        if (existingGroup is null)
            db.JournalGroups.Add(group);
        var sequence = await db.Journals.Where(x => x.OrganisationId == orgId).MaxAsync(x => (long?)x.Sequence, ct) ?? 0;
        var journals = new List<Guid>(events.Length);
        var changed = new HashSet<Guid> { group.Id };
        for (var index = 0; index < events.Length; index++)
        {
            var input = events[index];
            var wallet = accounts[input.WalletId];
            var calc = await CalculateAsync(db, cmd, input, wallet, accounts, system, existingGroup is null ? index : null, ct);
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
            db.Journals.Add(journal);
            db.JournalVersions.Add(version);
            db.JournalValuations.Add(valuation);
            db.JournalEntries.AddRange(calc.Lines.Select((x, i) => new JournalEntry
            {
                OrganisationId = orgId, ValuationId = valuation.Id, Ordinal = i + 1, AccountId = x.AccountId,
                Currency = x.Currency, Native = x.Native, Book = x.Book, Economic = x.Economic,
                RatePointId = x.RatePointId, StatementReference = x.StatementReference
            }));
            wallet.SetPosition(calc.Position, input.EffectiveAt);
            if (input.DestinationWalletId is { } target)
                accounts[target].SetPosition(calc.DestinationPosition
                    ?? throw new InvalidOperationException("The transfer did not return a destination position."), input.EffectiveAt);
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

    private static async Task<JournalCalculator> CalculateAsync(AlizepDbContext db, LedgerCommand cmd, JournalInput input,
        LedgerAccount wallet, Dictionary<Guid, LedgerAccount> accounts, Dictionary<string, Guid> system, int? index, CancellationToken ct)
    {
        try
        {
            var baseCurrency = cmd.Organisation.BaseCurrency;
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
                : await ResolveQuoteAsync(db, cmd, input, wallet, currency, baseCurrency, ct);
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

    private static string ValidateWallet(LedgerAccount wallet, DateTimeOffset effectiveAt, string field)
    {
        if (wallet.Kind != "wallet" || wallet.Currency is not { } currency)
            throw JournalProblem.Invalid(field, "Use a wallet account.");
        if (wallet.Archived)
            throw JournalProblem.Conflict("account_archived", "Restore the wallet before posting.", field);
        if (wallet.LastEffectiveAt > effectiveAt)
            throw JournalProblem.Conflict("replay_required", "Posting before existing wallet activity requires historical replay.", "effectiveAt");
        return currency;
    }

    private static void ValidateCategory(LedgerAccount account, string classification, string field)
    {
        if (account.Kind != "category" || account.Classification != classification || account.Code.StartsWith("SYS-", StringComparison.Ordinal))
            throw JournalProblem.Invalid(field, $"Use a non-system {classification} category.");
        if (account.Archived)
            throw JournalProblem.Conflict("account_archived", "Restore the category before posting.", field);
    }

    private static async Task<(decimal Rate, Guid? Point)> ResolveQuoteAsync(AlizepDbContext db, LedgerCommand cmd, JournalInput input,
        LedgerAccount wallet, string currency, string baseCurrency, CancellationToken ct)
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
        var quote = await RateEndpoints.Versions(db, cmd.Organisation.Id, cmd.Revision)
            .Where(x => x.Currency == currency && x.Rate != null && x.EffectiveFrom <= input.EffectiveAt)
            .OrderByDescending(x => x.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (quote?.Rate is not { } scheduled)
            throw JournalProblem.Conflict("missing_rate", "No applicable exchange rate.");
        return (scheduled, quote.Id);
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);
}
