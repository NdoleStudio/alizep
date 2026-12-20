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

    public void Post(JournalInput input)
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
            case "expense":
                Deduct(input.CategoryId!.Value, input.Amount, input.StatementReference);
                foreach (var fee in input.Fees)
                    Deduct(fee.CategoryId, fee.Amount, fee.StatementReference);
                break;
            default:
                throw new InvalidOperationException("An unsupported event reached the journal calculator.");
        }
        lines.AddRange(fxLines);
    }

    private decimal Convert(decimal amount) => LedgerMath.ConvertToBase(amount, rate);

    private void Deduct(Guid category, decimal amount, string? statementReference)
    {
        var value = Convert(amount);
        Move(-amount, -value, statementReference);
        Category(category, value, statementReference);
    }

    private void Move(decimal native, decimal economic, string? statementReference)
    {
        var move = Position.Apply(native, economic);
        if (move.ClosingNative != 0)
            lines.Add(new(walletId, currency, move.ClosingNative, move.ClosingBook,
                move.ClosingBook + move.RealisedFx, ratePointId, statementReference));
        if (move.OpeningNative != 0)
            lines.Add(new(walletId, currency, move.OpeningNative, move.OpeningBook, move.OpeningBook,
                ratePointId, statementReference));
        if (move.RealisedFx != 0)
        {
            var account = system[move.RealisedFx > 0 ? "realisedFxLoss" : "realisedFxGain"];
            fxLines.Add(new(account, baseCurrency, move.RealisedFx, move.RealisedFx, 0m, ratePointId, statementReference));
        }
        Position = move.After;
    }

    private void Category(Guid account, decimal amount, string? statementReference)
    {
        if (amount != 0)
            lines.Add(new(account, baseCurrency, amount, amount, amount, ratePointId, statementReference));
    }
}
