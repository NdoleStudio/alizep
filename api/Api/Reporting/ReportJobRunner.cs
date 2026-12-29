using Api.Data;
using Api.Ledger;

namespace Api.Reporting;

public sealed class ReportJobRunner(IReportJobRepository jobs, IOrganisationRepository organisations, IReportQueue queue, ICorrectionWorker corrections,
    TimeProvider clock, ILogger<ReportJobRunner> logger)
{
    public async Task DispatchAsync(Guid org, Guid id, CancellationToken ct)
    {
        if (!queue.Enabled) return;
        var delivery = await jobs.ReserveAsync(org, id, clock.GetUtcNow(), ct);
        if (delivery is null) return;
        try
        {
            await queue.EnqueueAsync(delivery, ct);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            await jobs.RecordDispatchFailureAsync(delivery, ct);
            logger.LogWarning("Dispatch unavailable for report job {JobId}; recovery will retry.", id);
        }
    }

    public async Task RecoverAsync(CancellationToken ct)
    {
        await corrections.RecoverAsync(ct);
        foreach (var delivery in await jobs.DueAsync(clock.GetUtcNow(), ct))
            await DispatchAsync(delivery.OrganisationId, delivery.JobId, ct);
        await jobs.PruneSupersededAsync(ct);
    }

    public async Task ProcessAsync(ReportDelivery delivery, CancellationToken ct)
    {
        if (delivery.Correction)
        {
            await corrections.ProcessAsync(delivery, ct);
            return;
        }
        var job = await jobs.ClaimAsync(delivery, clock.GetUtcNow(), ct);
        if (job is null) return;
        var org = await organisations.FindAsync(job.OrganisationId, ct);
        if (org is null) return;
        var batch = org.DisabledAt.HasValue ? new ReportBatch([], null, null)
            : await jobs.ComputeAsync(job, TimeZoneInfo.FindSystemTimeZoneById(org.TimeZone), ct);
        if (await jobs.ApplyAsync(delivery with { Dispatch = job.Dispatch }, batch, clock.GetUtcNow(), ct))
            await DispatchAsync(job.OrganisationId, job.Id, ct);
    }
}
