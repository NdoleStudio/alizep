using System.Globalization;
using System.Security.Claims;
using Api.Identity;
using Api.Ledger;
using static Api.Ledger.LedgerAdministration;

namespace Api.Reporting;

public sealed record StatementItem(Guid JournalId, DateTimeOffset EffectiveAt, long Sequence, int Ordinal,
    string Reference, string? StatementReference, string Native, string Book, string RunningNative, string RunningBook);
public sealed record AccountStatement(Guid AccountId, string Currency, string BaseCurrency, string TimeZone,
    DateTimeOffset From, DateTimeOffset Until, long Revision, DateTimeOffset? RecordedAt, string OpeningNative,
    string OpeningBook, string ClosingNative, string ClosingBook, StatementItem[] Items, string? Next);

internal static class StatementEndpoints
{
    public static void MapStatementEndpoints(this IEndpointRouteBuilder routes) =>
        Describe<AccountStatement>(routes.MapGet("/v1/organisations/{organisationId:guid}/accounts/{id:guid}/statement",
            GetAsync).WithTags("Reports"), "GetAccountStatement", AuthConstants.FinancialRead);

    private static Task<IResult> GetAsync(Guid organisationId, Guid id, string from, string until, ClaimsPrincipal user,
        LedgerAdministration ledger, IAccountRepository accounts, IStatementRepository statements,
        IDailyMovementRepository reports, CancellationToken ct, long? revision = null, string? after = null, int limit = 50) =>
        ledger.ReadAsync(organisationId, user, async (org, current) =>
        {
            if (!RateEndpoints.TryInstant(from, out var start))
                return Invalid("from", "Supply a timestamp with an explicit offset.");
            if (!RateEndpoints.TryInstant(until, out var end) || end <= start)
                return Invalid("until", "Supply a later timestamp with an explicit offset.");
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current || after is not null && revision is null)
                return Invalid("revision", "Use the ledger revision returned by the first page.");
            Guid? journal = null;
            int? ordinal = null;
            if (after is not null)
            {
                if (after.Length is < 34 or > 43 || after[32] != '.' ||
                    !Guid.TryParseExact(after.AsSpan(0, 32), "N", out var key) ||
                    !int.TryParse(after.AsSpan(33), NumberStyles.None, CultureInfo.InvariantCulture, out var line) || line < 1)
                    return Invalid("after", "Use a cursor from this statement.");
                journal = key;
                ordinal = line;
            }
            var account = await accounts.FindAsync(organisationId, id, ct);
            if (account is null)
                return Results.NotFound();
            if (account.Currency is null)
                return Invalid("id", "Select a posting account, not a group.");
            var slice = await statements.ReadAsync(organisationId, id, selected, start, end, journal, ordinal, limit + 1, ct);
            if (slice is null)
                return Invalid("after", "Use a cursor from this statement.");
            var items = slice.Items.Take(limit).Select(x => new StatementItem(x.JournalId, x.EffectiveAt, x.Sequence,
                x.Ordinal, x.Reference, x.StatementReference, Money(x.Native), Money(x.Book),
                Money(x.RunningNative), Money(x.RunningBook))).ToArray();
            var next = slice.Items.Length > limit
                ? FormattableString.Invariant($"{items[^1].JournalId:N}.{items[^1].Ordinal}") : null;
            return Results.Ok(new AccountStatement(id, account.Currency, org.BaseCurrency, org.TimeZone, start, end,
                selected, await reports.RecordedAtAsync(organisationId, selected, ct), Money(slice.OpeningNative),
                Money(slice.OpeningBook), Money(slice.ClosingNative), Money(slice.ClosingBook), items, next));
        }, ct);

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
