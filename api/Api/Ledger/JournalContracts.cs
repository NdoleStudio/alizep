using System.Globalization;
using System.Text.Json.Serialization;

namespace Api.Ledger;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateJournalGroupRequest(string Reference, JournalRequest[] Journals,
    string? Description = null, string? Source = null, string? ExternalId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JournalRequest(string Kind, string EffectiveAt, Guid WalletId, string Amount,
    Guid? CategoryId = null, string? BaseValue = null, string? Rate = null,
    JournalFeeRequest[]? Fees = null, string? StatementReference = null, string? Source = null,
    string? ExternalId = null, Guid? DestinationWalletId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JournalFeeRequest(Guid CategoryId, string Amount, string? StatementReference = null);

public sealed record JournalGroupReceipt(Guid Id, long Revision, Guid[] Journals);
public sealed record JournalGroupResponse(Guid Id, string Reference, string? Description, string? Source,
    string? ExternalId, Guid[] Journals);
public sealed record JournalGroupItem(Guid Id, string Reference, string? Description);
public sealed record JournalGroupPage(long Revision, JournalGroupItem[] Items, Guid? Next);
public sealed record JournalPostingResponse(Guid Id, Guid GroupId, long Sequence, long Revision,
    DateTimeOffset EffectiveAt, string Kind, JournalEntryResponse[] Entries);
public sealed record JournalEntryResponse(Guid AccountId, int Ordinal, string Currency, string Native,
    string Book, string Economic, Guid? RatePointId, string? StatementReference);

internal sealed record JournalInput(string Kind, DateTimeOffset EffectiveAt, Guid WalletId, decimal Amount,
    Guid? CategoryId, decimal? BaseValue, decimal? Rate, JournalFee[] Fees,
    string? StatementReference, string? Source, string? ExternalId, Guid? DestinationWalletId)
{
    public static JournalInput Parse(JournalRequest request, string? groupSource)
    {
        if (!RateEndpoints.TryInstant(request.EffectiveAt, out var effectiveAt))
            throw JournalProblem.Invalid("effectiveAt", "Use an ISO timestamp with an explicit offset and up to six fractional digits.");
        if (request.Fees is { Length: > 16 })
            throw JournalProblem.Invalid("fees", "Use at most 16 fee lines.");
        if (request.Kind is not ("openingFunds" or "openingDebt" or "collection" or "expense" or "transfer"))
            throw JournalProblem.Invalid("kind", "Use a supported economic event kind.");
        var fees = (request.Fees ?? []).Select(fee => fee is null
            ? throw JournalProblem.Invalid("fees", "Supply a fee object.")
            : new JournalFee(fee.CategoryId, PositiveMoney(fee.Amount, "fees"),
                Text(fee.StatementReference, 128, "fees.statementReference"))).ToArray();
        var opening = request.Kind is "openingFunds" or "openingDebt";
        if ((request.Kind is "collection" or "expense") != request.CategoryId.HasValue
            || (request.Kind == "transfer") != request.DestinationWalletId.HasValue
            || (!opening && request.BaseValue is not null)
            || (opening && (fees.Length != 0 || request.Rate is not null)))
            throw JournalProblem.Invalid("journals", "The fields do not match the selected event kind.");
        if (request.DestinationWalletId == request.WalletId)
            throw JournalProblem.Invalid("destinationWalletId", "Use a different destination wallet.");

        return new JournalInput(request.Kind, effectiveAt, request.WalletId, PositiveMoney(request.Amount, "amount"),
            request.CategoryId,
            request.BaseValue is null ? null : Money(request.BaseValue, "baseValue"),
            request.Rate is null ? null : ParseRate(request.Rate), fees,
            Text(request.StatementReference, 128, "statementReference"),
            Text(request.Source, 128, "source") ?? groupSource,
            Text(request.ExternalId, 128, "externalId"), request.DestinationWalletId);
    }

    public static string? Text(string? value, int limit, string field)
    {
        if (value is null)
            return null;
        var text = value.Trim();
        if (text.Length == 0 || text.Length > limit || text.Any(char.IsControl))
            throw JournalProblem.Invalid(field, $"Use between 1 and {limit} characters without control characters.");
        return text;
    }

    private static decimal Money(string input, string field)
    {
        try { return LedgerMath.Money(LedgerMath.Units(LedgerMath.ParseMoney(input))); }
        catch (FormatException) { throw JournalProblem.Invalid(field, "Use a decimal amount with at most two fractional digits."); }
    }

    private static decimal PositiveMoney(string input, string field)
    {
        var money = Money(input, field);
        return money > 0 ? money : throw JournalProblem.Invalid(field, "Use an amount greater than zero.");
    }

    private static decimal ParseRate(string input)
    {
        try
        {
            var rate = LedgerMath.ParseRate(input);
            return decimal.Parse(rate.ToString("0.############", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
        { throw JournalProblem.Invalid("rate", "Use a positive decimal rate with at most 12 fractional digits."); }
    }
}

internal sealed record JournalFee(Guid CategoryId, decimal Amount, string? StatementReference);

internal sealed class JournalProblem(IResult result) : Exception
{
    public IResult Result => result;
    public static JournalProblem Invalid(string field, string message) => new(LedgerAdministration.Invalid(field, message));
    public static JournalProblem Conflict(string code, string message) => new(LedgerAdministration.Conflict(code, message));
}
