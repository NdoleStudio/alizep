using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Api.Data;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

public sealed record RateChangeRequest(string Currency, string EffectiveFrom, [property: JsonRequired] string? Rate);
public sealed record ConfirmRateRequest(Guid PreviewId);
public sealed record RateResponse(Guid Id, string Currency, DateTimeOffset EffectiveFrom, string? Rate, long Revision);
public sealed record RatePage(long Revision, RateResponse[] Items, Guid? Next);
public sealed record RatePreviewResponse(Guid PreviewId, long Revision, string Currency,
    DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveUntil, string? Before, string? After, string? Rate);

internal static class RateEndpoints
{
    private const string PreviewOperation = "rate.previewed";

    public static void MapRateEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/rates").WithTags("Rates");
        Describe<RatePage>(group.MapGet("", ListAsync), "ListRates", AuthConstants.FinancialRead);
        Describe<RatePreviewResponse>(group.MapPost("/preview", PreviewAsync), "PreviewRate", AuthConstants.ClerkAdmin);
        Describe<RateResponse>(group.MapPost("/confirm", ConfirmAsync), "ConfirmRate", AuthConstants.ClerkAdmin);
    }

    internal static IQueryable<RatePoint> Versions(AlizepDbContext db, Guid orgId, long revision) =>
        db.RatePoints.AsNoTracking().Where(x => x.OrganisationId == orgId && x.Revision <= revision
            && !db.RatePoints.Any(next => next.OrganisationId == orgId
                && next.PreviousId == x.Id && next.Revision <= revision));

    private static Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        AlizepDbContext db, CancellationToken ct, string? currency = null, string? at = null, long? revision = null,
        Guid? after = null, int limit = 50) =>
        ledger.ReadAsync(organisationId, user, async (org, current) =>
        {
            if (limit is < 1 or > 100)
                return Invalid("limit", "Use a page size from 1 to 100.");
            if (after.HasValue && !revision.HasValue)
                return Invalid("revision", "Supply the revision returned by the first page.");
            var selected = revision ?? current;
            if (selected < 0 || selected > current)
                return Invalid("revision", "Select an existing ledger revision.");
            if (currency is not null && (!Supported(currency) || currency == org.BaseCurrency))
                return Invalid("currency", "Select a supported foreign currency.");

            var rates = Versions(db, organisationId, selected).Where(x => x.Rate != null);
            if (currency is not null)
                rates = rates.Where(x => x.Currency == currency);
            if (at is not null)
            {
                if (currency is null || after.HasValue || !TryInstant(at, out var instant))
                    return Invalid("at", "For a single quote supply currency and an offset timestamp without a cursor.");
                var quote = await rates.Where(x => x.EffectiveFrom <= instant)
                    .OrderByDescending(x => x.EffectiveFrom).FirstOrDefaultAsync(ct);
                return quote is null ? Conflict("missing_rate", "No applicable exchange rate.")
                    : Results.Ok(new RatePage(selected, [Response(quote)], null));
            }

            if (after is { } cursor)
            {
                var last = await rates.SingleOrDefaultAsync(x => x.Id == cursor, ct);
                if (last is null)
                    return Invalid("after", "Use a cursor from the same schedule and revision.");
                rates = rates.Where(x => x.EffectiveFrom > last.EffectiveFrom ||
                    x.EffectiveFrom == last.EffectiveFrom && x.Id.CompareTo(cursor) > 0);
            }
            var rows = await rates.OrderBy(x => x.EffectiveFrom).ThenBy(x => x.Id).Take(limit + 1).ToListAsync(ct);
            return Results.Ok(new RatePage(selected, rows.Take(limit).Select(Response).ToArray(),
                rows.Count > limit ? rows[limit - 1].Id : null));
        }, ct);

    private static Task<IResult> PreviewAsync(Guid organisationId, RateChangeRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, AlizepDbContext db,
        CancellationToken ct)
    {
        if (!TryInstant(request.EffectiveFrom, out var start))
            return Task.FromResult(Invalid("effectiveFrom", "Use an ISO 8601 timestamp with an offset and up to six fractional digits."));
        decimal? rate;
        try
        {
            rate = request.Rate is null ? null : LedgerMath.ParseRate(request.Rate);
        }
        catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException)
        {
            return Task.FromResult(Invalid("rate", "Use a positive decimal rate with up to 12 fractional digits."));
        }
        var input = new { request.Currency, start, rate = Format(rate) };
        return ledger.WriteAsync(organisationId, user, key, PreviewOperation, input,
            (org, revision, previewId) => PreparePreviewAsync(db, org, revision, previewId, request.Currency, start, rate, ct),
            (cmd, preview) => Task.FromResult(preview.Error ?? cmd.Accept(cmd.Key, preview.Value!)), ct);
    }

    private static async Task<(RatePreviewResponse? Value, IResult? Error)> PreparePreviewAsync(AlizepDbContext db,
        Organisation org, long revision, Guid previewId, string currency, DateTimeOffset start, decimal? rate,
        CancellationToken ct)
    {
        if (!Supported(currency) || currency == org.BaseCurrency)
            return (null, Invalid("currency", "Select a supported foreign currency."));
        // Rate history is append-only, so all reads at this revision see the same schedule.
        var schedule = Versions(db, org.Id, revision).Where(x => x.Currency == currency && x.Rate != null);
        var prior = await schedule.Where(x => x.EffectiveFrom <= start)
            .OrderByDescending(x => x.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (rate is null && prior?.EffectiveFrom != start)
            return (null, Results.NotFound());
        if (prior?.EffectiveFrom == start && rate == prior.Rate)
            return (null, Conflict("rate_unchanged", "That rate point already has this value."));
        var until = await schedule.Where(x => x.EffectiveFrom > start).MinAsync(x => (DateTimeOffset?)x.EffectiveFrom, ct);
        var resulting = rate ?? await schedule.Where(x => x.EffectiveFrom < start)
            .OrderByDescending(x => x.EffectiveFrom).Select(x => x.Rate).FirstOrDefaultAsync(ct);
        return (new RatePreviewResponse(previewId, revision, currency, start, until,
            Format(prior?.Rate), Format(resulting), Format(rate)), null);
    }

    private static Task<IResult> ConfirmAsync(Guid organisationId, ConfirmRateRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, AlizepDbContext db,
        CancellationToken ct) =>
        ledger.WriteAsync(organisationId, user, key, "rate.confirmed", request, async cmd =>
        {
            var receipt = await db.LedgerReceipts.FindAsync([organisationId, cmd.Actor, request.PreviewId], ct);
            if (receipt?.Operation != PreviewOperation)
                return Results.NotFound();
            var preview = JsonSerializer.Deserialize<RatePreviewResponse>(receipt.Response, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Invalid persisted rate preview.");
            if (preview.Revision != cmd.Revision)
                return Stale();
            var used =
                from entry in db.JournalEntries
                join rate in db.RatePoints on new { entry.OrganisationId, Id = entry.RatePointId }
                    equals new { rate.OrganisationId, Id = (Guid?)rate.Id }
                join valuation in db.JournalValuations on new { entry.OrganisationId, Id = entry.ValuationId }
                    equals new { valuation.OrganisationId, valuation.Id }
                join version in db.JournalVersions on new { valuation.OrganisationId, Id = valuation.VersionId }
                    equals new { version.OrganisationId, version.Id }
                where entry.OrganisationId == organisationId && rate.Currency == preview.Currency
                    && version.EffectiveAt >= preview.EffectiveFrom
                    && (preview.EffectiveUntil == null || version.EffectiveAt < preview.EffectiveUntil)
                select entry.Ordinal;
            if (await used.AnyAsync(ct))
                return Conflict("replay_required", "Changing a rate used in a posted journal requires historical replay.");
            // Include retired versions here: reinstating a removed point extends the same chain.
            var previous = await Versions(db, organisationId, cmd.Revision)
                .SingleOrDefaultAsync(x => x.Currency == preview.Currency && x.EffectiveFrom == preview.EffectiveFrom, ct);
            var point = new RatePoint
            {
                OrganisationId = organisationId, Currency = preview.Currency, EffectiveFrom = preview.EffectiveFrom,
                Rate = preview.Rate is null ? null : LedgerMath.ParseRate(preview.Rate),
                PreviousId = previous?.Id, Revision = cmd.Revision + 1
            };
            db.RatePoints.Add(point);
            return cmd.Accept(point.Id, Response(point), changedIds: [point.Id], effectiveFrom: point.EffectiveFrom);
        }, ct);

    internal static bool TryInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(text,
            ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);

    private static string? Format(decimal? rate) => rate?.ToString("0.############", CultureInfo.InvariantCulture);

    private static RateResponse Response(RatePoint point) =>
        new(point.Id, point.Currency, point.EffectiveFrom, Format(point.Rate), point.Revision);
}
