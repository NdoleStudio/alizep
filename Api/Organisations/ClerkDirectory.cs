using System.Net;
using System.Text.Json;
using Api.Data;
using Api.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Api.Organisations;

public sealed class ClerkDirectory(HttpClient client, AlizepDbContext db,
    ClerkDirectoryCache cache, TimeProvider clock)
{
    public async Task<bool> IsActiveAsync(string clerkOrganisationId, CancellationToken ct)
    {
        if (await DeletedAsync(clerkOrganisationId, ct))
            return false;
        using var gate = await cache.EnterAsync(clerkOrganisationId, ct);
        if (await DeletedAsync(clerkOrganisationId, ct))
            return false;
        if (cache.IsFresh(clerkOrganisationId, clock.GetUtcNow()))
            return true;
        try
        {
            using var response = await client.GetAsync(
                "organizations/" + Uri.EscapeDataString(clerkOrganisationId), ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return false;
            if (response.StatusCode != HttpStatusCode.OK)
                throw new DependencyUnavailableException("Clerk directory unavailable.");
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (body.RootElement.ValueKind != JsonValueKind.Object
                || body.RootElement.EnumerateObject().Count(x => x.Name == "id") != 1
                || !body.RootElement.TryGetProperty("id", out var id)
                || id.ValueKind != JsonValueKind.String || id.GetString() != clerkOrganisationId)
                throw new DependencyUnavailableException("Invalid Clerk directory response.");
            // A deletion delivered during the HTTP request must win over its response.
            if (await DeletedAsync(clerkOrganisationId, ct))
                return false;
            cache.Remember(clerkOrganisationId, clock.GetUtcNow());
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new DependencyUnavailableException("Clerk directory unavailable.");
        }
    }

    private Task<bool> DeletedAsync(string id, CancellationToken ct) =>
        db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, ct);
}

public sealed class ClerkDirectoryCache : IDisposable
{
    private readonly MemoryCache successes = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private readonly Dictionary<string, Gate> gates = new(StringComparer.Ordinal);

    public bool IsFresh(string id, DateTimeOffset now) =>
        successes.TryGetValue(id, out DateTimeOffset verifiedAt)
        && now >= verifiedAt && now < verifiedAt.AddSeconds(60);

    public void Remember(string id, DateTimeOffset now) =>
        successes.Set(id, now, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60), Size = 1
        });

    public async Task<IDisposable> EnterAsync(string id, CancellationToken ct)
    {
        Gate gate;
        lock (gates)
        {
            if (!gates.TryGetValue(id, out gate!))
                gates[id] = gate = new Gate();
            gate.Users++;
        }
        try
        {
            await gate.Semaphore.WaitAsync(ct);
            return new Lease(() => Release(id, gate, acquired: true));
        }
        catch
        {
            Release(id, gate, acquired: false);
            throw;
        }
    }

    private void Release(string id, Gate gate, bool acquired)
    {
        lock (gates)
        {
            if (acquired)
                gate.Semaphore.Release();
            if (--gate.Users == 0)
            {
                gates.Remove(id);
                gate.Semaphore.Dispose();
            }
        }
    }

    public void Dispose() => successes.Dispose();
    private sealed class Gate
    {
        public int Users;
        public SemaphoreSlim Semaphore { get; } = new(1);
    }
    private sealed class Lease(Action release) : IDisposable
    {
        private Action? action = release;
        public void Dispose() => Interlocked.Exchange(ref action, null)?.Invoke();
    }
}
