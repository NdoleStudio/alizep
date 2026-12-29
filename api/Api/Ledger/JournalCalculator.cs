namespace Api.Ledger;

internal sealed record PostingLine(Guid AccountId, string Currency, decimal Native, decimal Book, decimal Economic,
    Guid? RatePointId, string? StatementReference);

internal sealed class JournalCalculator(Guid walletId, string currency, string baseCurrency, WalletPosition position,
    IReadOnlyDictionary<string, Guid> system, decimal rate, Guid? ratePointId)
{
    private readonly List<PostingLine> lines = [];
    private readonly List<PostingLine> fxLines = [];
    public IReadOnlyList<PostingLine> Lines => lines;
    public WalletPosition Position { get; private set; } = position;
    public WalletPosition? DestinationPosition { get; private set; }

    public void Post(JournalInput input, (Guid Id, string Currency, WalletPosition Position)? destination)
    {
        switch (input.Kind)
        {
            case "openingFunds":
            case "openingDebt":
                var sign = input.Kind == "openingFunds" ? 1 : -1;
                var opening = sign * (input.BaseValue ?? input.Amount);
                Move(sign * input.Amount, opening, input.StatementReference);
                Category(system["openingEquity"], -opening, input.StatementReference);
                break;
            case "collection":
                var net = input.Amount - input.Fees.Sum(x => x.Amount);
                if (net < 0)
                    throw JournalProblem.Invalid("fees", "Collection deductions cannot exceed the gross amount.");
                var netBase = Convert(net);
                if (net != 0)
                    Move(net, netBase, input.StatementReference);
                var roundedTotal = netBase;
                foreach (var fee in input.Fees)
                {
                    var value = Convert(fee.Amount);
                    Category(fee.CategoryId, value, fee.StatementReference);
                    roundedTotal += value;
                }
                var gross = Convert(input.Amount);
                Category(input.CategoryId!.Value, -gross, input.StatementReference);
                // All deductions and the net share one quote and sum exactly to the gross in native units.
                Category(system["rounding"], gross - roundedTotal, null);
                break;
            case "funding":
            case "providerRefund":
            case "feeRecovery":
                var funding = Convert(input.Amount);
                Move(input.Amount, funding, input.StatementReference);
                Category(input.CategoryId!.Value, -funding, input.StatementReference);
                break;
            case "repayment":
            case "customerRefund":
            case "expense":
                Deduct(input.CategoryId!.Value, input.Amount, input.StatementReference);
                break;
            case "transfer" when destination is { } target:
                Transfer(input, target.Id, target.Position);
                break;
            case "exchange" when destination is { } receiving:
                Exchange(input, receiving.Id, receiving.Currency, receiving.Position);
                break;
            default:
                throw new InvalidOperationException("An unsupported event reached the journal calculator.");
        }
        if (input.Kind is "funding" or "repayment" or "expense" or "transfer")
            foreach (var fee in input.Fees)
                Deduct(fee.CategoryId, fee.Amount, fee.StatementReference);
        lines.AddRange(fxLines);
    }

    private decimal Convert(decimal amount) => LedgerMath.ConvertToBase(amount, rate);

    private void Exchange(JournalInput input, Guid id, string receiving, WalletPosition before)
    {
        var received = input.DestinationAmount!.Value;
        decimal? fixedValue = currency == baseCurrency ? input.Amount : receiving == baseCurrency ? received : null;
        if (fixedValue.HasValue && input.Rate.HasValue)
            throw JournalProblem.Invalid("rate", "The base-currency leg already specifies the consideration.");
        if (input.BaseValue is { } stated && (stated <= 0 || fixedValue.HasValue && fixedValue != stated))
            throw JournalProblem.Invalid("baseValue", "Use a positive consideration consistent with the base leg.");
        var consideration = fixedValue ?? input.BaseValue ?? (input.Rate.HasValue ? Convert(input.Amount)
            : throw JournalProblem.Invalid("baseValue", "Supply the base consideration or a source-currency quote."));
        Move(-input.Amount, -consideration, input.StatementReference);
        DestinationPosition = MoveWallet(id, before, received, consideration, null, input.StatementReference, receiving);
        foreach (var fee in input.Fees)
        {
            // Use actual quantities rather than a rounded display rate, even when fees exceed principal.
            var value = input.Rate.HasValue ? Convert(fee.Amount)
                : LedgerMath.ConvertByConsideration(consideration, fee.Amount, input.Amount);
            Move(-fee.Amount, -value, fee.StatementReference);
            Category(fee.CategoryId, value, fee.StatementReference);
        }
    }

    private void Transfer(JournalInput input, Guid destinationId, WalletPosition destination)
    {
        var owned = Math.Min(input.Amount, Math.Max(0m, Position.Native));
        var borrowed = input.Amount - owned;
        var ownedValue = owned == 0 ? 0m : LedgerMath.Allocate(Position.Book, owned, Position.Native);
        var borrowedValue = Convert(borrowed);
        // The owned and borrowed portions are separate source movements, not one blended-rate withdrawal.
        if (owned != 0)
            Position = MoveWallet(walletId, Position, -owned, -ownedValue, null, input.StatementReference);
        if (borrowed != 0)
            Move(-borrowed, -borrowedValue, input.StatementReference);
        var destinationValue = LedgerMath.Money(LedgerMath.Units(ownedValue) + LedgerMath.Units(borrowedValue));
        DestinationPosition = MoveWallet(destinationId, destination, input.Amount, destinationValue,
            borrowed != 0 ? ratePointId : null, input.StatementReference);
    }

    private void Deduct(Guid category, decimal amount, string? statementReference)
    {
        var value = Convert(amount);
        Move(-amount, -value, statementReference);
        Category(category, value, statementReference);
    }

    private void Move(decimal native, decimal economic, string? statementReference) =>
        Position = MoveWallet(walletId, Position, native, economic, ratePointId, statementReference);

    private WalletPosition MoveWallet(Guid id, WalletPosition before, decimal native, decimal economic,
        Guid? pointId, string? statementReference, string? destinationCurrency = null)
    {
        var move = before.Apply(native, economic);
        if (move.ClosingNative != 0)
            lines.Add(new(id, destinationCurrency ?? currency, move.ClosingNative, move.ClosingBook,
                move.ClosingBook + move.RealisedFx, pointId, statementReference));
        if (move.OpeningNative != 0)
            lines.Add(new(id, destinationCurrency ?? currency, move.OpeningNative, move.OpeningBook, move.OpeningBook,
                pointId, statementReference));
        if (move.RealisedFx != 0)
        {
            var account = system[move.RealisedFx > 0 ? "realisedFxLoss" : "realisedFxGain"];
            fxLines.Add(new(account, baseCurrency, move.RealisedFx, move.RealisedFx, 0m, pointId, statementReference));
        }
        return move.After;
    }

    private void Category(Guid account, decimal amount, string? statementReference)
    {
        if (amount != 0)
            lines.Add(new(account, baseCurrency, amount, amount, amount, ratePointId, statementReference));
    }
}
