using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class OrganisationTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string NewOrg() => $"org_{Guid.NewGuid():N}";

    [Theory]
    [InlineData("member")]
    [InlineData("owner")]
    public async Task Non_admin_cannot_initialise_an_organisation(string role)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.ClerkClient(NewOrg(), role);
        await AuthenticationTests.AssertProblem(await Create(client), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Anonymous_requests_require_authentication()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        await AuthenticationTests.AssertProblem(await Create(client), HttpStatusCode.Unauthorized, "unauthenticated");
        await AuthenticationTests.AssertProblem(await client.GetAsync("/v1/organisations/current", Ct),
            HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Fact]
    public async Task Create_repeat_conflict_and_member_reads_preserve_settings_and_one_audit()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(id);
        using var created = await Create(admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var localId = body.GetProperty("id").GetGuid();
        Assert.Equal(id, body.GetProperty("clerkOrganisationId").GetString());
        Assert.Equal("XAF", body.GetProperty("baseCurrency").GetString());
        Assert.Equal("Africa/Douala", body.GetProperty("timeZone").GetString());
        Assert.Equal($"/v1/organisations/{localId}", created.Headers.Location?.OriginalString);
        using var repeat = await Create(admin);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(localId, (await repeat.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        await AuthenticationTests.AssertProblem(await Create(admin, "USD"), HttpStatusCode.Conflict, "organisation_conflict");
        using var member = factory.ClerkClient(id, "member");
        foreach (var route in new[] { "/v1/organisations/current", $"/v1/organisations/{localId}" })
        {
            using var response = await member.GetAsync(route, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(localId, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        }
        await using var db = database.CreateContext();
        var audit = await db.AuditEvents.SingleAsync(x => x.OrganisationId == localId, Ct);
        Assert.Equal("clerk:user_foundation", audit.ActorId);
        Assert.Equal("organisation.created", audit.Action);
        Assert.Equal(localId.ToString(), audit.TargetId);
    }

    [Fact]
    public async Task Cross_organisation_and_missing_IDs_are_indistinguishable()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var owner = factory.ClerkClient(NewOrg());
        var id = (await (await Create(owner)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var other = factory.ClerkClient(NewOrg());
        factory.Directory.Outage = true;
        foreach (var target in new[] { id, Guid.NewGuid() })
            await AuthenticationTests.AssertProblem(await other.GetAsync($"/v1/organisations/{target}", Ct),
                HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Uninitialised_organisation_has_specific_code()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.ClerkClient(NewOrg(), "member");
        await AuthenticationTests.AssertProblem(await client.GetAsync("/v1/organisations/current", Ct),
            HttpStatusCode.NotFound, "organisation_not_initialised");
    }

    [Theory]
    [InlineData("FCFA", "Africa/Douala", "baseCurrency")]
    [InlineData("xaf", "Africa/Douala", "baseCurrency")]
    [InlineData("GBP", "UTC", "baseCurrency")]
    [InlineData("XAF", "W. Central Africa Standard Time", "timeZone")]
    [InlineData("XAF", "not-a-zone", "timeZone")]
    [InlineData("XAF", "", "timeZone")]
    [InlineData(null, "UTC", "baseCurrency")]
    [InlineData("XAF", null, "timeZone")]
    public async Task Invalid_settings_have_field_errors(string? currency, string? zone, string field)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.ClerkClient(NewOrg());
        using var response = await Create(client, currency, zone);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Theory]
    [InlineData("XAF")]
    [InlineData("NGN")]
    [InlineData("USD")]
    [InlineData("EUR")]
    public async Task Supported_currencies_and_UTC_are_accepted(string currency)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.ClerkClient(NewOrg());
        Assert.Equal(HttpStatusCode.Created, (await Create(client, currency, "UTC")).StatusCode);
    }

    [Theory]
    [InlineData(404, "{}", 404)]
    [InlineData(503, "{}", 503)]
    [InlineData(429, "{}", 503)]
    [InlineData(401, "{}", 503)]
    [InlineData(200, "{\"id\":\"org_wrong\"}", 503)]
    [InlineData(200, "invalid json", 503)]
    [InlineData(200, "[]", 503)]
    [InlineData(200, "{\"id\":42}", 503)]
    [InlineData(200, "{\"id\":\"wrong\",\"id\":\"$requested\"}", 503)]
    public async Task Directory_failures_never_create_organisations(int upstream, string body, int expected)
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        factory.Directory.Statuses[id] = (HttpStatusCode)upstream;
        factory.Directory.Bodies[id] = body.Replace("$requested", id, StringComparison.Ordinal);
        using var client = factory.ClerkClient(id);
        await AuthenticationTests.AssertProblem(await Create(client), (HttpStatusCode)expected,
            expected == 404 ? "not_found" : "dependency_unavailable");
        await using var db = database.CreateContext();
        Assert.False(await db.Organisations.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
    }

    [Fact]
    public async Task Cache_is_per_ID_expires_at_sixty_seconds_and_fails_closed()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.ClerkClient(id);
        Assert.Equal(HttpStatusCode.Created, (await Create(client)).StatusCode);
        factory.Directory.Outage = true;
        factory.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/organisations/current", Ct)).StatusCode);
        using var other = factory.ClerkClient(NewOrg());
        await AuthenticationTests.AssertProblem(await Create(other), HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
        factory.Clock.Advance(TimeSpan.FromSeconds(1));
        await AuthenticationTests.AssertProblem(await client.GetAsync("/v1/organisations/current", Ct),
            HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
        factory.Directory.Outage = false;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/organisations/current", Ct)).StatusCode);
        Assert.Equal(3, factory.Directory.Calls[id]);
    }

    [Fact]
    public async Task Directory_timeout_is_a_dependency_failure()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        factory.Directory.Timeout = true;
        using var client = factory.ClerkClient(NewOrg());
        await AuthenticationTests.AssertProblem(await Create(client), HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
    }

    [Fact]
    public async Task Concurrent_identical_onboarding_across_instances_creates_one_organisation_and_audit()
    {
        var id = NewOrg();
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        using var a = first.ClerkClient(id);
        using var b = second.ClerkClient(id);
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Create(i % 2 == 0 ? a : b)));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, x => Assert.Contains(x.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.OK }));
        await using var db = database.CreateContext();
        var organisation = await db.Organisations.SingleAsync(x => x.ClerkOrganisationId == id, Ct);
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.OrganisationId == organisation.Id, Ct));
        Assert.Equal(1, first.Directory.Calls[id]);
        Assert.Equal(1, second.Directory.Calls[id]);
    }

    [Fact]
    public async Task Browser_supplied_organisation_is_ignored_and_unknown_roles_cannot_read()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(id);
        using var created = await admin.PostAsJsonAsync("/v1/organisations/current", new
        {
            baseCurrency = "XAF", timeZone = "UTC", clerkOrganisationId = NewOrg(), organisationId = Guid.NewGuid()
        }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var organisation = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(id, organisation.GetProperty("clerkOrganisationId").GetString());
        using var unknown = factory.ClerkClient(id, "owner");
        using var noActive = factory.ClerkClient();
        foreach (var client in new[] { unknown, noActive })
        {
            await AuthenticationTests.AssertProblem(await client.GetAsync("/v1/organisations/current", Ct),
                HttpStatusCode.Forbidden, "forbidden");
            await AuthenticationTests.AssertProblem(await client.GetAsync($"/v1/organisations/{organisation.GetProperty("id").GetGuid()}", Ct),
                HttpStatusCode.Forbidden, "forbidden");
        }
    }

    [Fact]
    public async Task Concurrent_conflicting_settings_choose_one_winner_without_editing()
    {
        var id = NewOrg();
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        using var a = first.ClerkClient(id);
        using var b = second.ClerkClient(id);
        var responses = await Task.WhenAll(Create(a, "XAF"), Create(b, "USD"));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        var body = await responses.Single(x => x.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<JsonElement>(Ct);
        await using var db = database.CreateContext();
        var organisation = await db.Organisations.SingleAsync(x => x.ClerkOrganisationId == id, Ct);
        Assert.Equal(body.GetProperty("baseCurrency").GetString(), organisation.BaseCurrency);
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.OrganisationId == organisation.Id, Ct));
    }

    [Fact]
    public async Task Failed_existence_checks_are_not_cached_and_member_reads_recheck_after_expiry()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(id);
        factory.Directory.Statuses[id] = HttpStatusCode.NotFound;
        await AuthenticationTests.AssertProblem(await Create(admin), HttpStatusCode.NotFound, "not_found");
        factory.Directory.Statuses[id] = HttpStatusCode.OK;
        using var created = await Create(admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var local = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var member = factory.ClerkClient(id, "member");
        factory.Clock.Advance(TimeSpan.FromSeconds(60));
        factory.Directory.Outage = true;
        await AuthenticationTests.AssertProblem(await member.GetAsync($"/v1/organisations/{local}", Ct),
            HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
        factory.Directory.Outage = false;
        factory.Directory.Statuses[id] = HttpStatusCode.NotFound;
        await AuthenticationTests.AssertProblem(await member.GetAsync($"/v1/organisations/{local}", Ct),
            HttpStatusCode.NotFound, "not_found");
        Assert.Equal(4, factory.Directory.Calls[id]);
    }

    internal static Task<HttpResponseMessage> Create(HttpClient client, string? currency = "XAF",
        string? zone = "Africa/Douala") => client.PostAsJsonAsync("/v1/organisations/current",
            new { baseCurrency = currency, timeZone = zone }, Ct);
}
