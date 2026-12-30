using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class ApiKeyTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string NewOrg() => $"org_{Guid.NewGuid():N}";
    private static string Route(Guid id) => $"/v1/organisations/{id}/api-keys";

    [Fact]
    public async Task Audit_history_is_admin_only_paged_and_excludes_key_material()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = NewOrg();
        using var admin = app.ClerkClient(clerk);
        var org = await CreateOrganisation(admin);
        var created = await Create(admin, org);
        using var key = KeyClient(app, created.Token);
        using var member = app.ClerkClient(clerk, "member");
        using var outsider = app.ClerkClient(NewOrg());
        var other = await CreateOrganisation(outsider);
        var path = $"/v1/organisations/{org}/audit-events";
        Assert.Equal(HttpStatusCode.Unauthorized, (await key.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(path + "?limit=101", Ct)).StatusCode);
        var first = await admin.GetFromJsonAsync<JsonElement>(path + "?limit=1", Ct);
        var cursor = first.GetProperty("next").GetGuid();
        var last = await admin.GetFromJsonAsync<JsonElement>($"{path}?after={cursor}&limit=1", Ct);
        var rows = new[] { first, last }.Select(page => Assert.Single(page.GetProperty("items").EnumerateArray())).ToArray();
        Assert.Equal(2, rows.Select(x => x.GetProperty("id").GetGuid()).Distinct().Count());
        Assert.Contains(rows, x => x.GetProperty("action").GetString() == "key.created"
            && x.GetProperty("targetId").GetGuid() == created.Key.Id);
        Assert.Contains(rows, x => x.GetProperty("action").GetString() == "organisation.created");
        Assert.DoesNotContain(created.Token, first.GetRawText() + last.GetRawText());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await outsider.GetAsync($"/v1/organisations/{other}/audit-events?after={cursor}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Creation_returns_random_secret_once_and_persists_only_hash_with_atomic_audit()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        var first = await Create(admin, id, "  integration  ", ["financial:read", "financial:write"]);
        var second = await Create(admin, id);
        Assert.Equal("integration", first.Key.Name);
        Assert.NotEqual(first.Token, second.Token);
        Assert.StartsWith($"alizep_{first.Key.Id:N}.", first.Token);
        var secret = first.Token.Split('.')[1];
        Assert.Equal(43, secret.Length);
        Assert.Equal(32, Base64UrlEncoder.DecodeBytes(secret).Length);
        await using var db = database.CreateContext();
        var stored = await db.ApiKeys.SingleAsync(x => x.Id == first.Key.Id, Ct);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(first.Token)), stored.SecretHash);
        Assert.Equal("clerk:user_foundation", stored.CreatedBy);
        Assert.Equal(id, stored.OrganisationId);
        var audit = await db.AuditEvents.SingleAsync(x => x.TargetId == first.Key.Id.ToString(), Ct);
        Assert.Equal("key.created", audit.Action);
        Assert.Equal(stored.CreatedBy, audit.ActorId);
        Assert.Equal(stored.CreatedAt, audit.RecordedAt);
        using var list = await admin.GetAsync(Route(id), Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = await list.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(first.Token, body);
        Assert.DoesNotContain("secretHash", body);
        Assert.DoesNotContain("token", body);
        var keys = (await list.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToArray();
        Assert.Equal(2, keys.Length);
        Assert.All(keys, key => Assert.Equal(
            new[] { "createdAt", "id", "name", "revokedAt", "scopes" },
            key.EnumerateObject().Select(x => x.Name).Order().ToArray()));
        var rows = await db.Database.SqlQueryRaw<string>(
            """SELECT row_to_json(k)::text AS "Value" FROM "ApiKeys" k UNION ALL SELECT row_to_json(a)::text AS "Value" FROM "AuditEvents" a""")
            .ToListAsync(Ct);
        Assert.All(rows, row => Assert.DoesNotContain(first.Token, row));
    }

    [Fact]
    public async Task Anonymous_requests_cannot_manage_credentials()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        await Problem(await client.GetAsync(Route(id), Ct), 401, "unauthenticated");
        await Problem(await Post(client, id), 401, "unauthenticated");
        await Problem(await client.DeleteAsync($"{Route(id)}/{Guid.NewGuid()}", Ct), 401, "unauthenticated");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task Valid_name_boundaries_and_client_supplied_ownership_cannot_change_server_authority(int length)
    {
        var clerkId = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await CreateOrganisation(admin);
        var foreignId = Guid.NewGuid();
        using var response = await admin.PostAsJsonAsync(Route(id), new
        {
            name = "  " + new string('x', length) + "  ", scopes = new[] { "financial:read" },
            organisationId = foreignId, createdBy = "clerk:other", role = "admin", secretHash = new byte[32]
        }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var key = (await response.Content.ReadFromJsonAsync<CreatedKey>(Ct))!;
        Assert.Equal(length, key.Key.Name.Length);
        await using var db = database.CreateContext();
        var stored = await db.ApiKeys.SingleAsync(x => x.Id == key.Key.Id, Ct);
        Assert.Equal(id, stored.OrganisationId);
        Assert.Equal("clerk:user_foundation", stored.CreatedBy);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(key.Token)), stored.SecretHash);
        using var reader = KeyClient(factory, key.Token);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/v1/organisations/{id}", Ct)).StatusCode);
        await Problem(await reader.GetAsync($"/v1/organisations/{foreignId}", Ct), 404, "not_found");
    }

    [Fact]
    public async Task Read_key_is_tenant_bound_and_revocation_is_immediate_across_instances()
    {
        var clerkId = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var other = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        using var otherAdmin = other.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        var otherId = await CreateOrganisation(otherAdmin);
        var key = await Create(admin, id);
        using var reader = KeyClient(other, key.Token);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/v1/organisations/{id}", Ct)).StatusCode);
        foreach (var target in new[] { otherId, Guid.NewGuid() })
            await Problem(await reader.GetAsync($"/v1/organisations/{target}", Ct), 404, "not_found");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct)).StatusCode);
        await Problem(await reader.GetAsync($"/v1/organisations/{id}", Ct), 401, "unauthenticated");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct)).StatusCode);
        var listed = await admin.GetFromJsonAsync<KeySummary[]>(Route(id), Ct);
        Assert.NotNull(Assert.Single(listed!).RevokedAt);
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.TargetId == key.Key.Id.ToString()
            && x.Action == "key.revoked", Ct));
    }

    [Theory]
    [InlineData("financial:read", 200)]
    [InlineData("financial:write", 403)]
    public async Task Scopes_are_independent_and_keys_cannot_manage_credentials(string scope, int readStatus)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id, scopes: [scope]);
        using var client = KeyClient(factory, key.Token);
        Assert.Equal((HttpStatusCode)readStatus, (await client.GetAsync($"/v1/organisations/{id}", Ct)).StatusCode);
        // Clerk-only policies explicitly select Clerk, never promoting an API-key identity.
        await Problem(await client.GetAsync("/v1/me", Ct), 401, "unauthenticated");
        await Problem(await client.GetAsync("/v1/organisations/current", Ct), 401, "unauthenticated");
        await Problem(await client.GetAsync(Route(id), Ct), 401, "unauthenticated");
        await Problem(await Post(client, id), 401, "unauthenticated");
        await Problem(await client.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct), 401, "unauthenticated");
    }

    [Theory]
    [InlineData("member")]
    [InlineData("owner")]
    public async Task Non_admin_cannot_list_create_or_revoke(string role)
    {
        var clerkId = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id);
        using var client = factory.ClerkClient(clerkId, role);
        await Problem(await client.GetAsync(Route(id), Ct), 403, "forbidden");
        await Problem(await Post(client, id), 403, "forbidden");
        await Problem(await client.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct), 403, "forbidden");
    }

    [Fact]
    public async Task Management_hides_other_tenants_and_never_revokes_a_foreign_key()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var owner = factory.ClerkClient(NewOrg());
        using var outsider = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(owner);
        var ownId = await CreateOrganisation(outsider);
        var key = await Create(owner, id);
        foreach (var target in new[] { id, Guid.NewGuid() })
        {
            await Problem(await outsider.GetAsync(Route(target), Ct), 404, "not_found");
            await Problem(await Post(outsider, target), 404, "not_found");
            await Problem(await outsider.DeleteAsync($"{Route(target)}/{key.Key.Id}", Ct), 404, "not_found");
        }
        Assert.Empty((await outsider.GetFromJsonAsync<KeySummary[]>(Route(ownId), Ct))!);
        await Problem(await outsider.DeleteAsync($"{Route(ownId)}/{key.Key.Id}", Ct), 404, "not_found");
        await Problem(await owner.DeleteAsync($"{Route(id)}/{Guid.NewGuid()}", Ct), 404, "not_found");
        using var reader = KeyClient(factory, key.Token);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/v1/organisations/{id}", Ct)).StatusCode);
    }

    public static TheoryData<string?, string[]?, string> InvalidRequests => new()
    {
        { null, ["financial:read"], "name" },
        { "  ", ["financial:read"], "name" },
        { new string('x', 101), ["financial:read"], "name" },
        { "valid", null, "scopes" },
        { "valid", [], "scopes" },
        { "valid", ["financial:read", "financial:read"], "scopes" },
        { "valid", ["admin"], "scopes" },
        { "valid", ["financial:READ"], "scopes" },
        { "valid", [null!], "scopes" }
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Invalid_requests_have_field_errors_and_no_side_effects(string? name, string[]? scopes, string field)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        using var response = await admin.PostAsJsonAsync(Route(id), new { name, scopes }, Ct);
        await Problem(response, 400, "validation_failed");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
        await using var db = database.CreateContext();
        Assert.False(await db.ApiKeys.AnyAsync(x => x.OrganisationId == id, Ct));
        Assert.False(await db.AuditEvents.AnyAsync(x => x.OrganisationId == id && x.Action == "key.created", Ct));
    }

    [Fact]
    public async Task Malformed_unknown_and_wrong_secret_keys_are_unauthenticated()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id);
        var prefix = $"alizep_{key.Key.Id:N}.";
        foreach (var token in new[]
        {
            "", "not-a-key", key.Token + "x", key.Token + ".", key.Token + " ",
            " " + key.Token, prefix + new string('A', 42), prefix + new string('A', 44),
            prefix + new string('A', 42) + "=", prefix + new string('A', 42) + "B",
            prefix + new string('A', 43), $"alizep_{Guid.NewGuid():N}." + new string('A', 43)
        })
        {
            using var client = KeyClient(factory, token);
            await Problem(await client.GetAsync($"/v1/organisations/{id}", Ct), 401, "unauthenticated");
        }
    }

    [Fact]
    public async Task Ambiguous_credentials_are_rejected_before_authentication()
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(NewOrg());
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id);
        using var both = factory.ClerkClient();
        both.DefaultRequestHeaders.Add("X-Api-Key", key.Token);
        await Problem(await both.GetAsync(Route(id), Ct), 400, "ambiguous_credentials");
        foreach (var header in new[] { "X-Api-Key", "Authorization" })
        {
            using var repeated = factory.CreateClient();
            repeated.DefaultRequestHeaders.TryAddWithoutValidation(header, new[] { key.Token, key.Token });
            await Problem(await repeated.GetAsync(Route(id), Ct), 400, "ambiguous_credentials");
            using var combined = factory.CreateClient();
            combined.DefaultRequestHeaders.TryAddWithoutValidation(header, key.Token + "," + key.Token);
            await Problem(await combined.GetAsync(Route(id), Ct), 400, "ambiguous_credentials");
        }
    }

    [Theory]
    [InlineData("webhook")]
    [InlineData("disabled")]
    [InlineData("tombstone")]
    [InlineData("directory")]
    public async Task Inactive_organisations_deny_keys_and_credential_management(string cause)
    {
        var clerkId = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id);
        using var reader = KeyClient(factory, key.Token);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/v1/organisations/{id}", Ct)).StatusCode);
        await using var db = database.CreateContext();
        if (cause == "webhook")
            Assert.Equal(HttpStatusCode.NoContent,
                (await ClerkWebhookTests.Send(factory.CreateClient(), factory, ClerkWebhookTests.Delete(clerkId))).StatusCode);
        else if (cause == "disabled")
            await db.Organisations.Where(x => x.Id == id).ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.DisabledAt, DateTimeOffset.UtcNow), Ct);
        else if (cause == "tombstone")
        {
            db.ClerkDeletions.Add(new ClerkDeletion { ClerkOrganisationId = clerkId, RecordedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }
        else
        {
            factory.Clock.Advance(TimeSpan.FromSeconds(60));
            factory.Directory.Statuses[clerkId] = HttpStatusCode.NotFound;
        }
        await Problem(await reader.GetAsync($"/v1/organisations/{id}", Ct), 401, "unauthenticated");
        await Problem(await admin.GetAsync(Route(id), Ct), 404, "not_found");
        await Problem(await Post(admin, id), 404, "not_found");
        await Problem(await admin.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct), 404, "not_found");
    }

    [Fact]
    public async Task Expired_directory_cache_fails_closed_without_leaking_secrets_or_provider_bodies()
    {
        var clerkId = NewOrg();
        var logs = new CapturedLogs();
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var observed = factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        using var admin = observed.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(clerkId));
        var id = await CreateOrganisation(admin);
        var key = await Create(admin, id);
        using var client = observed.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key.Token);
        factory.Clock.Advance(TimeSpan.FromSeconds(60));
        factory.Directory.Outage = true;
        factory.Directory.Bodies[clerkId] = "private-provider-body-" + key.Token;
        using var response = await client.GetAsync($"/v1/organisations/{id}", Ct);
        await Problem(response, 503, "dependency_unavailable");
        await Problem(await admin.GetAsync(Route(id), Ct), 503, "dependency_unavailable");
        await Problem(await Post(admin, id), 503, "dependency_unavailable");
        await Problem(await admin.DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct), 503, "dependency_unavailable");
        using var badSecret = observed.CreateClient();
        badSecret.DefaultRequestHeaders.Add("X-Api-Key", $"alizep_{key.Key.Id:N}." + new string('A', 43));
        await Problem(await badSecret.GetAsync($"/v1/organisations/{id}", Ct), 401, "unauthenticated");
        Assert.DoesNotContain(key.Token, await response.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(key.Token, string.Join('\n', logs.Messages));
        Assert.DoesNotContain("private-provider-body", string.Join('\n', logs.Messages));
    }

    [Fact]
    public async Task Concurrent_revocations_across_instances_commit_exactly_one_audit()
    {
        var clerkId = NewOrg();
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        using var a = first.ClerkClient(clerkId);
        using var b = second.ClerkClient(clerkId);
        var id = await CreateOrganisation(a);
        var key = await Create(a, id);
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            (i % 2 == 0 ? a : b).DeleteAsync($"{Route(id)}/{key.Key.Id}", Ct)));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        await using var db = database.CreateContext();
        var stored = await db.ApiKeys.SingleAsync(x => x.Id == key.Key.Id, Ct);
        var audit = await db.AuditEvents.SingleAsync(x => x.TargetId == key.Key.Id.ToString() && x.Action == "key.revoked", Ct);
        Assert.Equal(stored.RevokedAt, audit.RecordedAt);
        Assert.Equal(id, audit.OrganisationId);
        Assert.Equal("clerk:user_foundation", audit.ActorId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Audit_failure_rolls_back_key_mutation_and_does_not_leak_or_misclassify(bool revoke)
    {
        var clerkId = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await CreateOrganisation(admin);
        var key = revoke ? await Create(admin, id) : null;
        await using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(new CorruptKeyAudit()))));
        using var client = failing.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(clerkId));
        using var response = revoke
            ? await client.DeleteAsync($"{Route(id)}/{key!.Key.Id}", Ct)
            : await Post(client, id);
        await Problem(response, 500, "internal_error");
        await using var db = database.CreateContext();
        Assert.False(await db.AuditEvents.AnyAsync(x => x.OrganisationId == id && x.Action == "key.revoked", Ct));
        if (revoke)
        {
            Assert.Null((await db.ApiKeys.SingleAsync(x => x.Id == key!.Key.Id, Ct)).RevokedAt);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route(id)}/{key!.Key.Id}", Ct)).StatusCode);
        }
        else
        {
            Assert.False(await db.ApiKeys.AnyAsync(x => x.OrganisationId == id, Ct));
            _ = await Create(admin, id);
        }
    }

    private sealed class CorruptKeyAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<AuditEvent>()
                .Where(x => x.Entity.Action.StartsWith("key.", StringComparison.Ordinal)))
                entry.Entity.Action = new string('x', 101);
            return ValueTask.FromResult(result);
        }
    }

    internal static async Task<Guid> CreateOrganisation(HttpClient admin)
    {
        using var response = await OrganisationTests.Create(admin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    internal static HttpClient KeyClient(FoundationFactory factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", token);
        return client;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, Guid id, string name = "integration", string[]? scopes = null) =>
        client.PostAsJsonAsync(Route(id), new { name, scopes = scopes ?? ["financial:read"] }, Ct);

    internal static async Task<CreatedKey> Create(HttpClient client, Guid id, string name = "integration", string[]? scopes = null)
    {
        using var response = await Post(client, id, name, scopes);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
        return (await response.Content.ReadFromJsonAsync<CreatedKey>(Ct))!;
    }

    private static Task Problem(HttpResponseMessage response, int status, string code) =>
        AuthenticationTests.AssertProblem(response, (HttpStatusCode)status, code);

    public sealed record KeySummary(Guid Id, string Name, string[] Scopes, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt);
    public sealed record CreatedKey(KeySummary Key, string Token);
}
