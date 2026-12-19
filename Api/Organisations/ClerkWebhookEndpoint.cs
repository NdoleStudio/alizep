using System.Net;
using System.Text;
using System.Text.Json;
using Api.Data;
using Api.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Organisations;

public static class ClerkWebhookEndpoint
{
    private const int BodyLimit = 1024 * 1024;

    public static void MapClerkWebhookEndpoint(this IEndpointRouteBuilder routes) =>
        routes.MapPost("/internal/clerk/webhook", HandleAsync).AllowAnonymous().ExcludeFromDescription();

    private static async Task<IResult> HandleAsync(HttpRequest request, AlizepDbContext db,
        IOptions<ClerkOptions> options, TimeProvider clock, CancellationToken ct)
    {
        if (request.ContentLength > BodyLimit)
            return Invalid(413);
        string body;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > BodyLimit)
                    return Invalid(413);
                buffer.Write(chunk, 0, read);
            }
            body = new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (DecoderFallbackException)
        {
            return Invalid();
        }

        var headers = new WebHeaderCollection();
        foreach (var name in new[] { "svix-id", "svix-timestamp", "svix-signature" })
        {
            if (!request.Headers.TryGetValue(name, out var values) || values.Count != 1
                || string.IsNullOrWhiteSpace(values[0]))
                return Invalid();
            headers[name] = values[0];
        }
        var messageId = headers["svix-id"]!;
        if (messageId.Length > 256)
            return Invalid();
        try
        {
            new Svix.Webhook(options.Value.WebhookSecret).Verify(body, headers);
        }
        catch (Svix.Exceptions.WebhookVerificationException)
        {
            return Invalid();
        }

        string eventType;
        string? clerkId = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!Object(root) || !Text(root, "type", 100, out eventType))
                return Invalid();
            if (eventType == "organization.deleted")
            {
                if (!root.TryGetProperty("data", out var data) || !Object(data)
                    || !Text(data, "id", 128, out clerkId)
                    || data.TryGetProperty("deleted", out var deleted) && deleted.ValueKind != JsonValueKind.True)
                    return Invalid();
            }
        }
        catch (JsonException)
        {
            return Invalid();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Receipt locks serialize duplicate delivery across processes, not just this instance.
        await LockAsync(db, "receipt:" + messageId, ct);
        if (await db.WebhookReceipts.AnyAsync(x => x.Id == messageId, ct))
            return Results.NoContent();
        var now = clock.GetUtcNow();
        if (clerkId is not null)
        {
            await LockAsync(db, "organisation:" + clerkId, ct);
            if (!await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == clerkId, ct))
                db.ClerkDeletions.Add(new ClerkDeletion { ClerkOrganisationId = clerkId, RecordedAt = now });
            var organisation = await db.Organisations.SingleOrDefaultAsync(x => x.ClerkOrganisationId == clerkId, ct);
            if (organisation is not null)
                organisation.DisabledAt ??= now;
        }
        db.WebhookReceipts.Add(new WebhookReceipt { Id = messageId, EventType = eventType, ProcessedAt = now });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static Task<int> LockAsync(AlizepDbContext db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private static bool Object(JsonElement value) => value.ValueKind == JsonValueKind.Object
        && value.EnumerateObject().Select(x => x.Name).Distinct(StringComparer.Ordinal).Count()
            == value.EnumerateObject().Count();

    private static bool Text(JsonElement value, string name, int limit, out string text)
    {
        text = "";
        if (!value.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        text = property.GetString()!;
        return !string.IsNullOrWhiteSpace(text) && text.Length <= limit;
    }

    private static IResult Invalid(int status = 400) => Results.Problem(statusCode: status, title: "Invalid webhook request",
        extensions: new Dictionary<string, object?> { ["code"] = "invalid_request" });
}
