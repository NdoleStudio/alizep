using Api.Ledger;

namespace Api.Reporting;

public sealed record StatementLine(Guid JournalId, DateTimeOffset EffectiveAt, long Sequence, int Ordinal,
    string Reference, string? StatementReference, decimal Native, decimal Book, decimal RunningNative, decimal RunningBook);
public sealed record StatementSlice(decimal OpeningNative, decimal OpeningBook, decimal ClosingNative, decimal ClosingBook,
    StatementLine[] Items);

public interface IStatementRepository
{
    Task<WalletPosition> PositionAtAsync(Guid org, Guid wallet, long revision, DateTimeOffset at, CancellationToken ct);
    Task<StatementSlice?> ReadAsync(Guid org, Guid account, long revision, DateTimeOffset from, DateTimeOffset until,
        Guid? afterJournal, int? afterOrdinal, int take, CancellationToken ct);
}
