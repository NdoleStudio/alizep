using System.Security.Claims;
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

internal static class CorrectionEndpoints
{
    public static void MapCorrections(this IEndpointRouteBuilder routes) =>
        Describe<CorrectionReceipt>(routes.MapPost("/v1/organisations/{organisationId:guid}/corrections", CorrectAsync)
            .WithTags("Journals"), "CorrectJournals", AuthConstants.FinancialWrite);

    private static async Task<IResult> CorrectAsync(Guid organisationId, ClaimsPrincipal user, CorrectionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, LedgerAdministration ledger, CorrectionReplay replay,
        CancellationToken ct)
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
            return await ledger.WriteAsync(organisationId, user, key, "journals.corrected", new { reason, changes },
                (org, revision, _) => replay.PrepareAsync(org, revision, changes, reason, ct),
                (cmd, plan) => replay.PublishAsync(cmd, plan, ct), ct);
        }
        catch (JournalProblem error)
        {
            return error.Result;
        }
    }
}
