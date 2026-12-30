using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class RateScheduleTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Start = "2026-10-01T01:00:00+01:00";
    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object body, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    }

    private static async Task<Guid> Preview(HttpClient client, string route, string? rate, string start = Start)
    {
        var body = await Read(await Post(client, route + "/preview",
            new { currency = "NGN", effectiveFrom = start, rate }));
        return body.GetProperty("previewId").GetGuid();
    }

    [Fact]
    public async Task Replacement_and_retirement_preserve_previous_schedule_revisions()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var route = $"/v1/organisations/{id}/rates";
        var previewKey = Guid.NewGuid();
        var preview = await Read(await Post(admin, route + "/preview",
            new { currency = "NGN", effectiveFrom = Start, rate = "0.5" }, previewKey));
        var previewId = preview.GetProperty("previewId").GetGuid();
        var initial = await Read(await admin.GetAsync(route, Ct));
        Assert.Equal(0L, initial.GetProperty("revision").GetInt64());
        Assert.Empty(initial.GetProperty("items").EnumerateArray());
        var key = Guid.NewGuid();
        var confirmation = await Read(await Post(admin, route + "/confirm", new { previewId }, key));
        Assert.Equal(1L, confirmation.GetProperty("revision").GetInt64());
        var samePreview = await Read(await Post(admin, route + "/preview",
            new { currency = "NGN", effectiveFrom = "2026-10-01T00:00:00Z", rate = "0.5000" }, previewKey));
        Assert.Equal(preview.GetRawText(), samePreview.GetRawText());
        var again = await Read(await Post(admin, route + "/confirm", new { previewId }, key));
        Assert.Equal(confirmation.GetRawText(), again.GetRawText());
        await AuthenticationTests.AssertProblem(await Post(admin, route + "/confirm", new { previewId }),
            HttpStatusCode.Conflict, "stale_revision");

        async Task Change(string? rate, string start = Start)
        {
            var next = await Preview(admin, route, rate, start);
            await Read(await Post(admin, route + "/confirm", new { previewId = next }));
        }
        async Task<string> Quote(string instant, long revision)
        {
            var response = await Read(await admin.GetAsync(
                $"{route}?currency=NGN&at={instant}&revision={revision}", Ct));
            return response.GetProperty("items")[0].GetProperty("rate").GetString()!;
        }

        await Change("0.600000000001", "2026-10-02T00:00:00Z");
        await Change("0.75", "2026-10-02T00:00:00Z");
        await Change(null, "2026-10-02T00:00:00Z");
        Assert.Equal("0.5", await Quote("2026-10-01T23:59:59Z", 2));
        Assert.Equal("0.600000000001", await Quote("2026-10-02T00:00:00Z", 2));
        Assert.Equal("0.75", await Quote("2026-10-02T00:00:00Z", 3));
        Assert.Equal("0.5", await Quote("2026-10-02T00:00:00Z", 4));
        await AuthenticationTests.AssertProblem(await admin.GetAsync(
            route + "?currency=NGN&at=2026-09-30T23:59:59Z", Ct), HttpStatusCode.Conflict, "missing_rate");
        await Change("0.8", "2026-10-02T00:00:00Z");
        Assert.Equal("0.8", await Quote("2026-10-02T00:00:00Z", 5));
        Assert.Equal("0.5", await Quote("2026-10-02T00:00:00Z", 4));
        var page = await Read(await admin.GetAsync(route + "?limit=1&revision=5", Ct));
        var cursor = page.GetProperty("next").GetGuid();
        var lastPage = await Read(await admin.GetAsync($"{route}?after={cursor}&limit=1&revision=5", Ct));
        Assert.Equal("0.8", lastPage.GetProperty("items")[0].GetProperty("rate").GetString());
        Assert.Equal(JsonValueKind.Null, lastPage.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task Only_the_previewing_admin_can_confirm_and_concurrent_proposals_cannot_both_win()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var route = $"/v1/organisations/{id}/rates";
        var a = await Preview(admin, route, "0.5");
        var b = await Preview(admin, route, "0.6");
        using var another = app.CreateClient();
        another.DefaultRequestHeaders.Authorization = new("Bearer",
            app.IssueToken(clerk, mutate: payload => payload["sub"] = "user_other"));
        Assert.Equal(HttpStatusCode.NotFound, (await Post(another, route + "/confirm", new { previewId = a })).StatusCode);
        using var member = app.ClerkClient(clerk, "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(member, route + "/confirm", new { previewId = b })).StatusCode);
        var responses = await Task.WhenAll(Post(admin, route + "/confirm", new { previewId = a }),
            Post(admin, route + "/confirm", new { previewId = b }));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        await AuthenticationTests.AssertProblem(responses.Single(r => r.StatusCode != HttpStatusCode.OK),
            HttpStatusCode.Conflict, "stale_revision");
        var schedule = await Read(await member.GetAsync(route, Ct));
        Assert.Single(schedule.GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("XAF", Start, "1")]
    [InlineData("GBP", Start, "1")]
    [InlineData("NGN", Start, "0")]
    [InlineData("NGN", Start, "0.1234567890123")]
    [InlineData("NGN", "2026-10-01T16:30:00", "0.5")]
    public async Task Invalid_quotes_cannot_be_previewed(string currency, string effectiveFrom, string rate)
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var result = await Post(admin, $"/v1/organisations/{id}/rates/preview", new { currency, effectiveFrom, rate });
        await AuthenticationTests.AssertProblem(result, HttpStatusCode.BadRequest, "validation_failed");
    }
}
