using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Api.Identity;
using Microsoft.AspNetCore.Mvc;
using static Api.Ledger.LedgerAdministration;

namespace Api.Ledger;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CorrectionRequest(string Reason, JournalChange[] Changes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record JournalChange(Guid JournalId, long ExpectedVersion, bool Void = false, JournalRequest? Replacement = null);

public sealed record CorrectionReceipt(long Revision, Guid[] Journals);
public sealed record CorrectionJobReceipt(Guid Id, long SourceRevision);
public sealed record CorrectionJobStatus(Guid Id, long SourceRevision, DateTimeOffset CreatedAt, string State,
    int Evaluated, int CompletedChunks, string? Failure, long? PublishedRevision);

internal static class CorrectionEndpoints
{
    public static void MapCorrections(this IEndpointRouteBuilder routes)
    {
        Describe<CorrectionReceipt>(routes.MapPost("/v1/organisations/{organisationId:guid}/corrections", CorrectAsync)
            .WithTags("Journals"), "CorrectJournals", AuthConstants.FinancialWrite);
        var jobs = routes.MapGroup("/v1/organisations/{organisationId:guid}/correction-jobs").WithTags("Journals");
        Describe<CorrectionJobReceipt>(jobs.MapPost("", StartAsync), "StartCorrectionJob", AuthConstants.ClerkAdmin, 202);
        Describe<CorrectionJobStatus>(jobs.MapGet("/{id:guid}", StatusAsync), "GetCorrectionJob", AuthConstants.FinancialRead);
        Describe<CorrectionJobReceipt>(jobs.MapPost("/{id:guid}/resume", ResumeAsync), "ResumeCorrectionJob", AuthConstants.ClerkAdmin, 202);
    }

    private static Task<IResult> CorrectAsync(Guid organisationId, ClaimsPrincipal user, CorrectionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, CorrectionReplay replay,
        CancellationToken ct) =>
        SubmitAsync(organisationId, user, request, key, ledger, replay, null, ct);

    private static Task<IResult> StartAsync(Guid organisationId, ClaimsPrincipal user, CorrectionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, CorrectionReplay replay,
        ICorrectionJobRepository jobs, ICorrectionWorker worker, CancellationToken ct) =>
        SubmitAsync(organisationId, user, request, key, ledger, replay, (jobs, worker), ct);

    private static async Task<IResult> SubmitAsync(Guid organisationId, ClaimsPrincipal user, CorrectionRequest request,
        string key, LedgerAdministration ledger, CorrectionReplay replay,
        (ICorrectionJobRepository Jobs, ICorrectionWorker Worker)? background, CancellationToken ct)
    {
        try
        {
            var reason = JournalInput.Text(request.Reason, 512, "reason");
            if (reason is null)
                return Invalid("reason", "Explain why this correction is necessary.");
            if (request.Changes is not { Length: >= 1 and <= 50 })
                return Invalid("changes", "Supply between 1 and 50 changes.");
            var changes = new Dictionary<Guid, CorrectionReplay.Change>();
            for (var i = 0; i < request.Changes.Length; i++)
            {
                var change = request.Changes[i];
                if (change is null || change.JournalId == Guid.Empty || change.ExpectedVersion < 1
                    || change.Void == (change.Replacement is not null))
                    return Invalid($"changes[{i}]", "Identify a version and supply either a replacement or void: true.");
                var replacement = change.Replacement is null ? null : JournalInput.Parse(change.Replacement, null);
                if (!changes.TryAdd(change.JournalId, new(change.ExpectedVersion, replacement)))
                    return Invalid($"changes[{i}].journalId", "Change each journal only once.");
            }
            if (background is { } dispatch)
            {
                Guid? created = null;
                var result = await ledger.WriteAsync(organisationId, user, key, "correctionJob.requested", new { reason, changes },
                    (org, revision, _) => dispatch.Worker.Enabled
                        ? replay.PrepareJobAsync(org, revision, changes, reason, ct)
                        : Task.FromResult<(ReplayProgress? Progress, IResult? Error)>((null, Unavailable())),
                    (cmd, prepared) =>
                    {
                        if (prepared.Error is not null) return Task.FromResult(prepared.Error);
                        var job = new CorrectionJob
                        {
                            OrganisationId = organisationId,
                            Id = Guid.CreateVersion7(),
                            Actor = cmd.Actor,
                            SourceRevision = cmd.Revision,
                            CreatedAt = cmd.RecordedAt,
                            DueAt = cmd.RecordedAt,
                            Progress = JsonSerializer.Serialize(prepared.Progress, JsonSerializerOptions.Web)
                        };
                        dispatch.Jobs.Add(job);
                        created = job.Id;
                        return Task.FromResult(Accepted(cmd, job));
                    }, ct);
                if (created.HasValue) await dispatch.Worker.DispatchAsync(organisationId, created.Value, ct);
                return result;
            }
            return await ledger.WriteAsync(organisationId, user, key, "journals.corrected", new { reason, changes },
                (org, revision, _) => replay.PrepareAsync(org, revision, changes, reason, ct),
                (cmd, plan) => replay.PublishAsync(cmd, plan, ct), ct);
        }
        catch (JournalProblem error)
        {
            return error.Result;
        }
    }

    private static Task<IResult> StatusAsync(Guid organisationId, Guid id, ClaimsPrincipal user, LedgerAdministration ledger,
        ICorrectionJobRepository jobs, CancellationToken ct) =>
        ledger.ReadAsync(organisationId, user, async (_, _) =>
        {
            var job = await jobs.FindAsync(organisationId, id, ct);
            return job is null || job.RatePreview ? Results.NotFound() : Results.Ok(new CorrectionJobStatus(job.Id, job.SourceRevision,
                job.CreatedAt, job.State, job.Evaluated, job.Chunk, job.Failure,
                job.State == "completed" ? job.SourceRevision + 1 : null));
        }, ct);

    private static async Task<IResult> ResumeAsync(Guid organisationId, Guid id, ClaimsPrincipal user,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, ICorrectionJobRepository jobs,
        ICorrectionWorker worker, CancellationToken ct)
    {
        var resumed = false;
        var result = await ledger.WriteAsync(organisationId, user, key, "correctionJob.resumed", id, async cmd =>
        {
            if (!worker.Enabled) return Unavailable();
            var job = await jobs.FindAsync(organisationId, id, ct);
            if (job is null || job.RatePreview && job.Actor != cmd.Actor) return Results.NotFound();
            if (cmd.Revision != job.SourceRevision) return Stale();
            resumed = await jobs.ResumeAsync(organisationId, id, cmd.RecordedAt, ct);
            return resumed ? Accepted(cmd, job) : Conflict("job_not_resumable", "Only exhausted deliveries can be resumed.");
        }, ct);
        if (resumed) await worker.DispatchAsync(organisationId, id, ct);
        return result;
    }

    private static IResult Accepted(LedgerCommand cmd, CorrectionJob job) =>
        cmd.Accept(job.Id, new CorrectionJobReceipt(job.Id, job.SourceRevision), 202,
            location: job.RatePreview
                ? $"/v1/organisations/{job.OrganisationId}/rates/preview-jobs/{job.Id}"
                : $"/v1/organisations/{job.OrganisationId}/correction-jobs/{job.Id}");

    internal static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Correction jobs are not configured.",
        extensions: new Dictionary<string, object?> { ["code"] = "jobs_unavailable" });
}
