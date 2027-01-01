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
    string? ExternalId = null, Guid? DestinationWalletId = null, string? DestinationAmount = null,
    Guid? RefundOf = null, int? FeeIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notes = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JournalFeeRequest(Guid CategoryId, string Amount, string? StatementReference = null);

public sealed record JournalGroupReceipt(Guid Id, long Revision, Guid[] Journals);
public sealed record JournalGroupResponse(Guid Id, string Reference, string? Description, string? Source,
    string? ExternalId, Guid[] Journals);
public sealed record JournalGroupItem(Guid Id, string Reference, string? Description, DateTimeOffset? EffectiveAt = null);
public sealed record JournalGroupPage(long Revision, JournalGroupItem[] Items, Guid? Next);
public sealed record JournalPostingResponse(Guid Id, Guid GroupId, long Sequence, long Revision, long Version,
    DateTimeOffset EffectiveAt, string Kind, string? Source, string? ExternalId, JournalFactsResponse Facts,
    JournalEntryResponse[] Entries);
public sealed record JournalFactsResponse(Guid WalletId, string Amount, Guid? CategoryId, string? BaseValue,
    string? Rate, string? StatementReference, JournalFeeRequest[] Fees, Guid? DestinationWalletId, string? DestinationAmount,
    Guid? RefundOf, int? FeeIndex, string? Notes = null);
public sealed record JournalEntryResponse(Guid AccountId, int Ordinal, string Currency, string Native,
    string Book, string Economic, Guid? RatePointId, string? StatementReference);

internal sealed record JournalInput(string Kind, DateTimeOffset EffectiveAt, Guid WalletId, decimal Amount,
    Guid? CategoryId, decimal? BaseValue, decimal? Rate, JournalFee[] Fees,
    string? StatementReference, string? Source, string? ExternalId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DestinationWalletId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? DestinationAmount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? RefundOf,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FeeIndex,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notes = null)
{
    public static JournalInput Parse(JournalRequest request, string? groupSource)
    {
        if (!RateEndpoints.TryInstant(request.EffectiveAt, out var effectiveAt))
            throw JournalProblem.Invalid("effectiveAt", "Use an ISO timestamp with an explicit offset and up to six fractional digits.");
        if (request.Fees is { Length: > 16 })
            throw JournalProblem.Invalid("fees", "Use at most 16 fee lines.");
        if (request.Kind is not ("openingFunds" or "openingDebt" or "collection" or "expense" or "transfer"
            or "exchange" or "funding" or "repayment" or "customerRefund" or "providerRefund" or "feeRecovery"))
            throw JournalProblem.Invalid("kind", "Use a supported economic event kind.");
        if (request.WalletId == Guid.Empty)
            throw JournalProblem.Invalid("walletId", "Supply a nonempty wallet identifier.");
        if (request.DestinationWalletId == Guid.Empty || request.DestinationWalletId == request.WalletId)
            throw JournalProblem.Invalid("destinationWalletId", "Supply a distinct destination wallet identifier.");
        if (request.CategoryId == Guid.Empty)
            throw JournalProblem.Invalid("categoryId", "Supply a nonempty category identifier.");
        var fees = (request.Fees ?? []).Select((fee, i) =>
        {
            var path = $"fees[{i}]";
            if (fee is null)
                throw JournalProblem.Invalid(path, "Supply a fee object.");
            if (fee.CategoryId == Guid.Empty)
                throw JournalProblem.Invalid(path + ".categoryId", "Supply a nonempty category identifier.");
            return new JournalFee(fee.CategoryId, PositiveMoney(fee.Amount, path + ".amount"),
                Text(fee.StatementReference, 128, path + ".statementReference"));
        }).ToArray();
        var opening = request.Kind is "openingFunds" or "openingDebt";
        var linked = request.Kind is "customerRefund" or "providerRefund" or "feeRecovery";
        if (linked != request.RefundOf.HasValue || request.RefundOf == Guid.Empty)
            throw JournalProblem.Invalid("refundOf", "Supply an original journal only for a refund or fee recovery.");
        if ((request.Kind == "feeRecovery") != request.FeeIndex.HasValue || request.FeeIndex is < 0 or > 15)
            throw JournalProblem.Invalid("feeIndex", "Supply the zero-based original fee index only for a fee recovery.");
        if (linked && fees.Length != 0)
            throw JournalProblem.Invalid("fees", "Record each returned fee separately.");
        if ((request.Kind is "collection" or "expense" or "funding" or "repayment") != request.CategoryId.HasValue
            || (request.Kind is "transfer" or "exchange") != request.DestinationWalletId.HasValue
            || (request.Kind == "exchange") != (request.DestinationAmount is not null)
            || (!opening && request.Kind != "exchange" && request.BaseValue is not null)
            || (request.Kind == "exchange" && request.BaseValue is not null && request.Rate is not null)
            || (opening && (fees.Length != 0 || request.Rate is not null)))
            throw JournalProblem.Invalid(null, "The fields do not match the selected event kind.");

        return new JournalInput(request.Kind, effectiveAt, request.WalletId, PositiveMoney(request.Amount, "amount"),
            request.CategoryId,
            request.BaseValue is null ? null : Money(request.BaseValue, "baseValue"),
            request.Rate is null ? null : ParseRate(request.Rate), fees,
            Text(request.StatementReference, 128, "statementReference"),
            Text(request.Source, 128, "source") ?? groupSource,
            Text(request.ExternalId, 128, "externalId"), request.DestinationWalletId,
            request.DestinationAmount is null ? null : PositiveMoney(request.DestinationAmount, "destinationAmount"),
            request.RefundOf, request.FeeIndex, Text(request.Notes, 512, "notes"));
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

internal sealed class JournalProblem(string? path, string message, string? code) : Exception(message)
{
    public string Code => code ?? "validation_failed";
    public IResult Result => code is null
        ? LedgerAdministration.Invalid(path ?? "journals", Message)
        : Results.Problem(statusCode: 409, title: Message, detail: path is null ? null : $"Event field: {path}.",
            extensions: new Dictionary<string, object?> { ["code"] = code });

    public JournalProblem At(int? eventIndex) => eventIndex is null ? this :
        new(path is null ? $"journals[{eventIndex}]" : $"journals[{eventIndex}].{path}", Message, code);

    public static JournalProblem Invalid(string? field, string message) => new(field, message, null);
    public static JournalProblem Conflict(string code, string message, string? field = null) => new(field, message, code);
}
