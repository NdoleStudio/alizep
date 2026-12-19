namespace Api.Ledger;

public readonly record struct WalletPosition
{
    public decimal Native { get; }
    public decimal Book { get; }

    public WalletPosition(decimal native, decimal book)
    {
        LedgerMath.Units(native);
        LedgerMath.Units(book);
        if (book != 0 && Math.Sign(native) != Math.Sign(book))
            throw new ArgumentOutOfRangeException(nameof(book), "Book value must follow the native balance.");

        Native = native;
        Book = book;
    }

    public WalletMovement Apply(decimal nativeDelta, decimal economicDelta)
    {
        ArgumentOutOfRangeException.ThrowIfZero(nativeDelta);
        var direction = Math.Sign(nativeDelta);
        if (economicDelta != 0 && direction != Math.Sign(economicDelta))
            throw new ArgumentOutOfRangeException(nameof(economicDelta), "Value must follow the native movement.");

        var native = LedgerMath.Money(LedgerMath.Units(Native) + LedgerMath.Units(nativeDelta));
        var quantity = Math.Abs(nativeDelta);
        var closed = Math.Sign(Native) == -direction ? Math.Min(Math.Abs(Native), quantity) : 0m;
        var closingBook = closed == 0m ? 0m
            : direction * LedgerMath.Allocate(Math.Abs(Book), closed, Math.Abs(Native));
        var closingEconomic = direction * LedgerMath.Allocate(Math.Abs(economicDelta), closed, quantity);

        // A crossing closes the old pool at book cost and opens the other side at the deal value.
        var openingBook = economicDelta - closingEconomic;
        var book = LedgerMath.Money(LedgerMath.Units(Book) + LedgerMath.Units(closingBook)
            + LedgerMath.Units(openingBook));
        var closingNative = direction * closed;
        return new WalletMovement(new WalletPosition(native, book), closingNative, closingBook,
            nativeDelta - closingNative, openingBook, closingEconomic - closingBook);
    }
}

public readonly record struct WalletMovement(
    WalletPosition After,
    decimal ClosingNative,
    decimal ClosingBook,
    decimal OpeningNative,
    decimal OpeningBook,
    decimal RealisedFx);
