using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Api.Data;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

public sealed record RateChangeRequest(string Currency, string EffectiveFrom, [property: JsonRequired] string? Rate);
public sealed record ConfirmRateRequest(Guid PreviewId);
public sealed record RateResponse(Guid Id, string Currency, DateTimeOffset EffectiveFrom, string? Rate, long Revision);
public sealed record RatePage(long Revision, RateResponse[] Items, Guid? Next);
public sealed record RateJobStatus(Guid Id, long SourceRevision, string State, int Evaluated, string? Failure, RatePreviewResponse? Preview);
public sealed record RateWalletChange(Guid AccountId, string Currency, string NativeChange, string BookChange);
public sealed record RateImpact(int JournalCount, string OperatingProfitChange, string RealisedFxChange, RateWalletChange[] Wallets);
public sealed record RatePreviewResponse(Guid PreviewId, long Revision, string Currency,
    DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveUntil, string? Before, string? After, string? Rate, RateImpact? Impact);

internal static class RateEndpoints
{
    private const string PreviewOperation = "rate.previewed";

    public static void MapRateEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/rates").WithTags("Rates");
        Describe<CorrectionJobReceipt>(group.MapPost("/preview-jobs", QueuePreviewAsync), "QueueRatePreview", AuthConstants.ClerkAdmin, 202);
        Describe<RateJobStatus>(group.MapGet("/preview-jobs/{id:guid}", ReadPreviewAsync), "GetRatePreviewJob", AuthConstants.ClerkAdmin);
        Describe<RateResponse>(group.MapPost("/preview-jobs/{id:guid}/confirm", PublishPreviewAsync), "ConfirmRatePreviewJob", AuthConstants.ClerkAdmin);
        Describe<RatePage>(group.MapGet("", ListAsync), "ListRates", AuthConstants.FinancialRead);
        Describe<RatePreviewResponse>(group.MapPost("/preview", PreviewAsync), "PreviewRate", AuthConstants.ClerkAdmin);
        Describe<RateResponse>(group.MapPost("/confirm", ConfirmAsync), "ConfirmRate", AuthConstants.ClerkAdmin);
    }

    private static async Task<IResult> QueuePreviewAsync(Guid organisationId, RateChangeRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IRateRepository rates,
        ICorrectionJobRepository jobs, ICorrectionWorker worker, CancellationToken ct)
    {
        if (!TryInstant(request.EffectiveFrom, out var start))
            return Invalid("effectiveFrom", "Supply an ISO instant with an explicit offset.");
        decimal? rate;
        try { rate = request.Rate is null ? null : LedgerMath.ParseRate(request.Rate); }
        catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException)
        {
            return Invalid("rate", "Use a positive decimal rate with up to 12 fractional digits.");
        }
        var currency = request.Currency;
        Guid? created = null;
        var result = await ledger.WriteAsync(organisationId, user, key, "ratePreview.requested",
            new { currency, start, rate = Format(rate) }, async cmd =>
            {
                if (!worker.Enabled) return CorrectionEndpoints.Unavailable();
                if (!Supported(currency) || currency == cmd.Organisation.BaseCurrency)
                    return Invalid("currency", "Select a supported foreign currency.");
                var prior = await rates.QuoteAsync(organisationId, cmd.Revision, currency, start, ct);
                if (rate is null && prior?.EffectiveFrom != start) return Results.NotFound();
                if (prior?.EffectiveFrom == start && prior.Rate == rate)
                    return Conflict("rate_unchanged", "That rate point already has this value.");
                var until = await rates.NextAsync(organisationId, cmd.Revision, currency, start, ct);
                var previous = await rates.VersionAtAsync(organisationId, cmd.Revision, currency, start, ct);
                var wallets = await rates.WalletsAsync(organisationId, currency, ct);
                if (wallets.Length == 0 || cmd.Revision == 0)
                    return Conflict("no_rate_dependencies", "Use a synchronous preview for this currency.");
                var point = new RatePoint
                {
                    OrganisationId = organisationId, Currency = currency, EffectiveFrom = start,
                    Rate = rate, Revision = cmd.Revision + 1, PreviousId = previous?.Id
                };
                var effective = rate.HasValue ? point : start == DateTimeOffset.MinValue ? null :
                    await rates.QuoteAsync(organisationId, cmd.Revision, currency, start.AddTicks(-10), ct);
                var progress = new ReplayProgress(start, [], [], [], wallets.ToHashSet(), [point.Id])
                {
                    Schedule = new(point, until, effective),
                    Preview = new RatePreviewResponse(point.Id, cmd.Revision, currency, start, until, Format(prior?.Rate),
                        Format(effective?.Rate), Format(rate), null)
                };
                var job = new CorrectionJob
                {
                    OrganisationId = organisationId, Id = point.Id, Actor = cmd.Actor, SourceRevision = cmd.Revision, RatePreview = true,
                    CreatedAt = cmd.RecordedAt, DueAt = cmd.RecordedAt, Progress = JsonSerializer.Serialize(progress, JsonSerializerOptions.Web)
                };
                jobs.Add(job);
                created = job.Id;
                return cmd.Accept(job.Id, new CorrectionJobReceipt(job.Id, cmd.Revision), 202,
                    location: $"/v1/organisations/{organisationId}/rates/preview-jobs/{job.Id}");
            }, ct);
        if (created.HasValue) await worker.DispatchAsync(organisationId, created.Value, ct);
        return result;
    }

    private static Task<IResult> ReadPreviewAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        LedgerAdministration ledger, ICorrectionJobRepository jobs, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, current) =>
        {
            var job = await jobs.FindAsync(organisationId, id, ct);
            if (job is null || !job.RatePreview || job.Actor != "clerk:" + user.FindFirstValue("sub")) return Results.NotFound();
            var preview = job.State == "preview"
                ? JsonSerializer.Deserialize<ReplayProgress>(job.Progress, JsonSerializerOptions.Web)?.Preview : null;
            if (job.State == "preview" && current != job.SourceRevision) return Stale();
            return Results.Ok(new RateJobStatus(id, job.SourceRevision, job.State, job.Evaluated, job.Failure, preview));
        }, ct);

    private static Task<IResult> PublishPreviewAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, ICorrectionJobRepository jobs,
        ICorrectionWorker worker, CancellationToken ct) =>
        ledger.WriteAsync(organisationId, user, key, "ratePreview.confirmed", id, async cmd =>
        {
            if (!worker.Enabled) return CorrectionEndpoints.Unavailable();
            var job = await jobs.FindAsync(organisationId, id, ct);
            if (job is null || !job.RatePreview || job.Actor != cmd.Actor) return Results.NotFound();
            if (job.SourceRevision != cmd.Revision) return Stale();
            var point = await jobs.ConfirmRateAsync(organisationId, id, cmd.Actor, cmd.Revision, cmd.RecordedAt, ct);
            return point is null ? Conflict("preview_not_ready", "Wait for a complete preview.") : cmd.Accept(id, Response(point));
        }, ct);

    private static Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user, LedgerAdministration ledger,
        IRateRepository db, CancellationToken ct, string? currency = null, string? at = null, long? revision = null,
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

            if (at is not null)
            {
                if (currency is null || after.HasValue || !TryInstant(at, out var instant))
                    return Invalid("at", "For a single quote supply currency and an offset timestamp without a cursor.");
                var quote = await db.QuoteAsync(organisationId, selected, currency, instant, ct);
                return quote is null ? Conflict("missing_rate", "No applicable exchange rate.")
                    : Results.Ok(new RatePage(selected, [Response(quote)], null));
            }

            var rows = await db.PageAsync(organisationId, selected, currency, after, limit + 1, ct);
            if (rows is null)
                return Invalid("after", "Use a cursor from the same schedule and revision.");
            return Results.Ok(new RatePage(selected, rows.Take(limit).Select(Response).ToArray(),
                rows.Length > limit ? rows[limit - 1].Id : null));
        }, ct);

    private static Task<IResult> PreviewAsync(Guid organisationId, RateChangeRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IRateRepository db,
        CorrectionReplay replay, CancellationToken ct)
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
            (org, revision, previewId) => PreparePreviewAsync(db, replay, org, revision, previewId, request.Currency, start, rate, ct),
            (cmd, preview) => Task.FromResult(preview.Error ?? cmd.Accept(cmd.Key, preview.Value!)), ct);
    }

    private static async Task<(RatePreviewResponse? Value, IResult? Error)> PreparePreviewAsync(IRateRepository db, CorrectionReplay replay,
        Organisation org, long revision, Guid previewId, string currency, DateTimeOffset start, decimal? rate,
        CancellationToken ct)
    {
        if (!Supported(currency) || currency == org.BaseCurrency)
            return (null, Invalid("currency", "Select a supported foreign currency."));
        // Rate history is append-only, so all reads at this revision see the same schedule.
        var prior = await db.QuoteAsync(org.Id, revision, currency, start, ct);
        if (rate is null && prior?.EffectiveFrom != start)
            return (null, Results.NotFound());
        if (prior?.EffectiveFrom == start && rate == prior.Rate)
            return (null, Conflict("rate_unchanged", "That rate point already has this value."));
        var until = await db.NextAsync(org.Id, revision, currency, start, ct);
        var resulting = rate ?? await db.BeforeAsync(org.Id, revision, currency, start, ct);
        var prepared = await replay.PrepareRateAsync(org, revision, new RatePoint
        {
            OrganisationId = org.Id, Currency = currency, EffectiveFrom = start, Rate = rate, Revision = revision + 1
        }, until, ct);
        if (prepared.Error is not null) return (null, prepared.Error);
        return (new RatePreviewResponse(previewId, revision, currency, start, until,
            Format(prior?.Rate), Format(resulting), Format(rate), prepared.Plan?.Impact), null);
    }

    private sealed record Confirmation(RatePoint? Point, CorrectionReplay.Plan? Plan, IResult? Error);

    private static Task<IResult> ConfirmAsync(Guid organisationId, ConfirmRateRequest request, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, IRateRepository db, ILedgerStore store,
        CorrectionReplay replay, CancellationToken ct) =>
        ledger.WriteAsync<Confirmation>(organisationId, user, key, "rate.confirmed", request, async (org, revision, _) =>
        {
            var actor = "clerk:" + user.FindFirstValue("sub");
            var receipt = await store.ReceiptAsync(organisationId, actor, request.PreviewId, ct);
            if (receipt?.Operation != PreviewOperation)
                return new(null, null, Results.NotFound());
            var preview = JsonSerializer.Deserialize<RatePreviewResponse>(receipt.Response, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Invalid persisted rate preview.");
            if (preview.Revision != revision)
                return new(null, null, Stale());
            // Include retired versions here: reinstating a removed point extends the same chain.
            var previous = await db.VersionAtAsync(organisationId, revision, preview.Currency, preview.EffectiveFrom, ct);
            var point = new RatePoint
            {
                OrganisationId = organisationId, Currency = preview.Currency, EffectiveFrom = preview.EffectiveFrom,
                Rate = preview.Rate is null ? null : LedgerMath.ParseRate(preview.Rate),
                PreviousId = previous?.Id, Revision = revision + 1
            };
            var proposed = await replay.PrepareRateAsync(org, revision, point, preview.EffectiveUntil, ct);
            if (proposed.Error is not null) return new(null, null, proposed.Error);
            if (JsonSerializer.Serialize(preview.Impact) != JsonSerializer.Serialize(proposed.Plan?.Impact))
                return new(null, null, Stale());
            return new(point, proposed.Plan, null);
        }, async (cmd, prepared) =>
        {
            if (prepared.Error is not null) return prepared.Error;
            var point = prepared.Point!;
            db.Add(point);
            if (prepared.Plan is { } plan) await replay.StageAsync(cmd, plan, ct);
            return cmd.Accept(point.Id, Response(point), changedIds: [point.Id, .. prepared.Plan?.Changed ?? []],
                effectiveFrom: point.EffectiveFrom);
        }, ct);

    internal static bool TryInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(text,
            ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);

    private static string? Format(decimal? rate) => rate?.ToString("0.############", CultureInfo.InvariantCulture);

    private static RateResponse Response(RatePoint point) =>
        new(point.Id, point.Currency, point.EffectiveFrom, Format(point.Rate), point.Revision);
}
