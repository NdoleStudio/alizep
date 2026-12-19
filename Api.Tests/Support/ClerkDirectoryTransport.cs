using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Api.Tests.Support;

public sealed class ClerkDirectoryTransport : HttpMessageHandler
{
    public ConcurrentDictionary<string, HttpStatusCode> Statuses { get; } = new();
    public ConcurrentDictionary<string, string> Bodies { get; } = new();
    public ConcurrentDictionary<string, int> Calls { get; } = new();
    public Func<string, CancellationToken, Task>? BeforeResponse { get; set; }
    public bool Outage { get; set; }
    public bool Timeout { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://directory.alizep.test/v1/", request.RequestUri!.GetLeftPart(UriPartial.Authority) + "/v1/");
        Assert.StartsWith("/v1/organizations/", request.RequestUri.AbsolutePath);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("sk_test_foundation_not_a_credential", request.Headers.Authorization?.Parameter);
        var id = Uri.UnescapeDataString(request.RequestUri.AbsolutePath["/v1/organizations/".Length..]);
        Calls.AddOrUpdate(id, 1, (_, count) => count + 1);
        if (BeforeResponse is not null)
            await BeforeResponse(id, ct);
        if (Timeout)
            throw new TaskCanceledException("Synthetic transport timeout");
        return new HttpResponseMessage(Outage ? HttpStatusCode.ServiceUnavailable
            : Statuses.GetValueOrDefault(id, HttpStatusCode.OK))
        {
            Content = new StringContent(Bodies.GetValueOrDefault(id, $$"""{"id":"{{id}}"}"""),
                Encoding.UTF8, "application/json")
        };
    }
}

public sealed class MutableTimeProvider : TimeProvider
{
    private long ticks = DateTimeOffset.UtcNow.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
}
