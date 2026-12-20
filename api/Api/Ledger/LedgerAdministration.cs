using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Api.Data;
using Api.Identity;
using Api.Organisations;
using Microsoft.EntityFrameworkCore;

namespace Api.Ledger;

internal sealed class LedgerAdministration(AlizepDbContext db, OrganisationAccess access, TimeProvider clock)
{
    public async Task<IResult> ReadAsync(Guid id, ClaimsPrincipal user,
        Func<Organisation, long, Task<IResult>> read, CancellationToken ct)
    {
        if (await access.FindAsync(id, user, ct) is not { } organisation)
            return Results.NotFound();
        // A page and its revision must describe one snapshot, even during a concurrent publish.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = await read(organisation, await RevisionAsync(id, ct));
        await transaction.CommitAsync(ct);
        return result;
    }

    public Task<IResult> WriteAsync(Guid id, ClaimsPrincipal user, string key, string operation,
        object input, Func<LedgerCommand, Task<IResult>> execute, CancellationToken ct) =>
        WriteAsync<object?>(id, user, key, operation, input, null, (command, _) => execute(command), ct);

    public async Task<IResult> WriteAsync<T>(Guid id, ClaimsPrincipal user, string key, string operation, object input,
        Func<Organisation, long, Guid, Task<T>>? prepare, Func<LedgerCommand, T, Task<IResult>> execute, CancellationToken ct)
    {
        if (await access.FindAsync(id, user, ct) is not { } organisation)
            return Results.NotFound();
        if (!Guid.TryParseExact(key, "D", out var commandId) || commandId == Guid.Empty)
            return Invalid("Idempotency-Key", "Supply one nonempty UUID.");

        var integration = user.Identities.FirstOrDefault(identity =>
            identity.IsAuthenticated && identity.AuthenticationType == AuthConstants.ApiKeyScheme);
        Guid? keyId = null;
        if (integration is not null)
        {
            if (!Guid.TryParse(integration.FindFirst(AuthConstants.KeyIdClaim)?.Value, out var boundKey))
                return Results.Unauthorized();
            keyId = boundKey;
        }
        var actor = keyId is { } integrationId ? $"api-key:{integrationId}" : "clerk:" + user.FindFirstValue("sub");
        var caller = keyId.HasValue ? "integration" : actor;
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, input }));
        long? sourceRevision = null;
        T proposal = default!;
        // A receipt found here only skips preparation; access and the receipt itself are still checked under the lock.
        if (prepare is not null && !await db.LedgerReceipts.AnyAsync(x =>
                x.OrganisationId == id && x.Caller == caller && x.Key == commandId, ct))
        {
            var revision = await RevisionAsync(id, ct);
            sourceRevision = revision;
            proposal = await prepare(organisation, revision, commandId);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = "organisation:" + organisation.ClerkOrganisationId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        if (await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == organisation.ClerkOrganisationId, ct)
            || !await db.Organisations.AnyAsync(x => x.Id == id && x.DisabledAt == null, ct))
            return Results.NotFound();
        if (keyId.HasValue && !await db.ApiKeys.AnyAsync(x =>
            x.Id == keyId && x.OrganisationId == id && x.RevokedAt == null
            && x.Scopes.Contains("financial:write"), ct))
            return Results.Unauthorized();

        var prior = await db.LedgerReceipts.FindAsync([id, caller, commandId], ct);
        if (prior is not null)
            return prior.Fingerprint.SequenceEqual(fingerprint)
                ? LedgerCommand.Respond(prior)
                : Conflict("idempotency_conflict", "That idempotency key was used for another command.");

        var current = await RevisionAsync(id, ct);
        if (prepare is not null && sourceRevision != current)
            return Stale();
        var command = new LedgerCommand(db, organisation, actor, caller, operation, commandId, fingerprint, current, clock.GetUtcNow());
        var result = await execute(command, proposal);
        if (command.Accepted)
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        return result;
    }

    private async Task<long> RevisionAsync(Guid id, CancellationToken ct) =>
        await db.LedgerRevisions.Where(x => x.OrganisationId == id).MaxAsync(x => (long?)x.Number, ct) ?? 0;

    public static bool Supported(string? currency) => currency is "XAF" or "NGN" or "USD" or "EUR";

    public static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    public static IResult Conflict(string code, string title) =>
        Results.Problem(statusCode: 409, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    public static IResult Stale() => Conflict("stale_revision", "The ledger changed. Refresh and try again.");

    public static RouteHandlerBuilder Describe<T>(RouteHandlerBuilder route, string name, string policy, int status = 200) =>
        route.WithName(name).RequireAuthorization(policy).Produces<T>(status).ProducesValidationProblem()
            .ProducesProblem(401).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
}

internal sealed class LedgerCommand(AlizepDbContext db, Organisation organisation, string actor, string caller, string operation,
    Guid key, byte[] fingerprint, long revision, DateTimeOffset now)
{
    public Organisation Organisation => organisation;
    public string Actor => actor;
    public Guid Key => key;
    public long Revision => revision;
    public DateTimeOffset RecordedAt => now;
    public bool Accepted { get; private set; }

    public IResult Accept(Guid target, object response, int status = 200, Guid[]? changedIds = null,
        DateTimeOffset? effectiveFrom = null, string? location = null)
    {
        // A preview gets a replayable receipt and audit, but does not publish a ledger revision.
        if (changedIds is not null)
            db.LedgerRevisions.Add(new LedgerRevision
            {
                OrganisationId = organisation.Id, Number = revision + 1, ActorId = actor, Operation = operation,
                RecordedAt = now, ChangedIds = changedIds, EffectiveFrom = effectiveFrom
            });
        var json = JsonSerializer.Serialize(response, JsonSerializerOptions.Web);
        var receipt = new LedgerReceipt
        {
            OrganisationId = organisation.Id, Caller = caller, Key = key, Operation = operation,
            Fingerprint = fingerprint, Status = status, Response = json, Location = location
        };
        db.LedgerReceipts.Add(receipt);
        db.AuditEvents.Add(new AuditEvent
        {
            OrganisationId = organisation.Id, ActorId = actor, Action = operation, TargetId = target.ToString(),
            RecordedAt = now
        });
        Accepted = true;
        return Respond(receipt);
    }

    internal static IResult Respond(LedgerReceipt receipt) => new ReceiptResult(receipt);

    private sealed class ReceiptResult(LedgerReceipt receipt) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            if (receipt.Location is { } location)
                context.Response.Headers.Location = location;
            return Results.Content(receipt.Response, "application/json", statusCode: receipt.Status).ExecuteAsync(context);
        }
    }
}
