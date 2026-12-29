using System.Globalization;
using System.Security.Claims;
using Api.Ledger;

namespace Api.Reporting;

public sealed record WalletOverview(DateTimeOffset At, long Revision, string BaseCurrency, string Book,
    string? MarketValue, string? UnrealisedFx, CurrencyPosition[] Currencies);
public sealed record CurrencyPosition(string Currency, int Wallets, string Native, string Book, string? MarketValue,
    string? UnrealisedFx);

internal static class WalletOverviewEndpoint
{
    private sealed class Position(decimal? rate)
    {
        public int Count { get; private set; }
        public decimal Native { get; private set; }
        public decimal Book { get; private set; }
        public decimal? Market { get; private set; } = 0m;

        public void Add(CurrentWallet wallet)
        {
            Count++;
            Native += wallet.Native;
            Book += wallet.Book;
            if (wallet.Native == 0) return;
            // Match the individual valuation endpoint: round each wallet before consolidation.
            Market += rate.HasValue ? Math.Sign(wallet.Native) *
                LedgerMath.ConvertToBase(Math.Abs(wallet.Native), rate.Value) : null;
        }
    }

    public static Task<IResult> GetAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        IAccountRepository accounts, IRateRepository rates, TimeProvider clock, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (org, revision) =>
        {
            var at = clock.GetUtcNow();
            var positions = new SortedDictionary<string, Position>(StringComparer.Ordinal);
            Guid? cursor = null;
            try
            {
                while (true)
                {
                    var wallets = await accounts.WalletsAsync(org.Id, cursor, 512, ct);
                    foreach (var wallet in wallets)
                    {
                        if (!positions.TryGetValue(wallet.Currency, out var position))
                        {
                            var rate = wallet.Currency == org.BaseCurrency ? 1m :
                                (await rates.QuoteAsync(org.Id, revision, wallet.Currency, at, ct))?.Rate;
                            positions.Add(wallet.Currency, position = new Position(rate));
                        }
                        position.Add(wallet);
                    }
                    if (wallets.Length < 512) break;
                    cursor = wallets[^1].Id;
                }
                var book = positions.Values.Sum(x => x.Book);
                decimal? market = positions.Values.Any(x => x.Market is null) ? null : positions.Values.Sum(x => x.Market);
                return Results.Ok(new WalletOverview(at, revision, org.BaseCurrency, Money(book),
                    Format(market), Format(market - book), positions.Select(pair =>
                        new CurrencyPosition(pair.Key, pair.Value.Count, Money(pair.Value.Native), Money(pair.Value.Book),
                            Format(pair.Value.Market), Format(pair.Value.Market - pair.Value.Book))).ToArray()));
            }
            catch (OverflowException)
            {
                return LedgerAdministration.Conflict("valuation_overflow", "This valuation exceeds the supported money range.");
            }
        }, ct);

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);
    private static string? Format(decimal? amount) => amount.HasValue ? Money(amount.Value) : null;
}
