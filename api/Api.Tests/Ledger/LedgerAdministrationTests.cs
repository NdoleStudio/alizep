using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Ledger;
using Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class LedgerAdministrationTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Org() => $"org_{Guid.NewGuid():N}";
    private static string PathFor(Guid id, string path) => $"/v1/organisations/{id}/{path}";
    private static object Wallet(string code, Guid? parentId = null) =>
        new { code, name = "Provider", kind = "wallet", classification = "asset", currency = "NGN", parentId };

    private static async Task<HttpResponseMessage> Post(HttpClient client, Guid id, string path, object body,
        Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, PathFor(id, path))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    }

    private static async Task<JsonElement> Create(HttpClient admin, Guid id, object input) =>
        await Read(await Post(admin, id, "accounts", input), HttpStatusCode.Created);

    [Fact]
    public async Task Concurrent_retries_publish_one_account_revision_and_audit()
    {
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        var clerk = Org();
        using var admin = first.ClerkClient(clerk);
        using var other = second.ClerkClient(clerk);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var key = Guid.NewGuid();
        var results = await Task.WhenAll(Post(admin, id, "accounts", Wallet("provider"), key),
            Post(other, id, "accounts", Wallet("provider"), key));
        var location = results[0].Headers.Location;
        Assert.NotNull(location);
        Assert.Equal(location, results[1].Headers.Location);
        var created = await Read(results[0], HttpStatusCode.Created);
        var replay = await Read(results[1], HttpStatusCode.Created);
        Assert.Equal(PathFor(id, $"accounts/{created.GetProperty("id").GetGuid()}"), location.OriginalString);
        Assert.Equal(created.GetRawText(), replay.GetRawText());
        Assert.Equal(1L, created.GetProperty("revision").GetInt64());
        Assert.Equal("0.00", created.GetProperty("native").GetString());
        Assert.Equal("0.00", created.GetProperty("book").GetString());
        await AuthenticationTests.AssertProblem(await Post(admin, id, "accounts", Wallet("different"), key),
            HttpStatusCode.Conflict, "idempotency_conflict");
        await AuthenticationTests.AssertProblem(await Post(admin, id, "accounts", Wallet("provider")),
            HttpStatusCode.Conflict, "account_code_exists");
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.AuditEvents.CountAsync(x =>
            x.OrganisationId == id && x.Action == "account.created", Ct));
    }

    [Fact]
    public async Task Chart_respects_tenant_role_key_scope_and_mandatory_idempotency()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = Org();
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        using var stranger = app.ClerkClient(Org());
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var created = await Create(admin, id, Wallet("provider"));
        var account = created.GetProperty("id").GetGuid();
        var path = PathFor(id, $"accounts/{account}");
        using var read = ApiKeyTests.KeyClient(app, (await ApiKeyTests.Create(admin, id)).Token);
        using var write = ApiKeyTests.KeyClient(app,
            (await ApiKeyTests.Create(admin, id, scopes: ["financial:write"])).Token);
        foreach (var client in new[] { member, read })
            Assert.Equal("NGN", (await Read(await client.GetAsync(path, Ct))).GetProperty("currency").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await write.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(member, id, "accounts", Wallet("no"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(write, id, "accounts", Wallet("no"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync(PathFor(id, "accounts"), Wallet("no"), Ct)).StatusCode);
        var otherId = await ApiKeyTests.CreateOrganisation(stranger);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.GetAsync(PathFor(otherId, $"accounts/{account}"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Post(stranger, otherId, "accounts", Wallet("bad", account))).StatusCode);
        var otherAccount = await Create(stranger, otherId, Wallet("provider"));
        await AuthenticationTests.AssertProblem(await stranger.GetAsync(
            PathFor(otherId, $"accounts?after={account}&revision={otherAccount.GetProperty("revision").GetInt64()}"), Ct),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Archive_preserves_history_and_requires_active_parent_for_restore()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient(Org());
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var group = await Create(admin, id, new { code = "BANK", name = "Bank", kind = "group", classification = "asset" });
        var parent = group.GetProperty("id").GetGuid();
        var child = (await Create(admin, id, Wallet("A", parent))).GetProperty("id").GetGuid();
        await AuthenticationTests.AssertProblem(await Post(admin, id, $"accounts/{parent}/archive", new { }),
            HttpStatusCode.Conflict, "account_in_use");
        var archived = await Read(await Post(admin, id, $"accounts/{child}/archive", new { }));
        Assert.True(archived.GetProperty("archived").GetBoolean());
        await Read(await Post(admin, id, $"accounts/{parent}/archive", new { }));
        Assert.Equal(HttpStatusCode.Conflict,
            (await Post(admin, id, $"accounts/{child}/restore", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, id, "accounts", Wallet("B", parent))).StatusCode);
        await Read(await Post(admin, id, $"accounts/{parent}/restore", new { }));
        var restored = await Read(await Post(admin, id, $"accounts/{child}/restore", new { }));
        Assert.False(restored.GetProperty("archived").GetBoolean());
        var chart = await Read(await admin.GetAsync(PathFor(id, "accounts"), Ct));
        var accounts = chart.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(6, accounts.Length);
        var equity = accounts.Single(x => x.GetProperty("role").GetString() == "openingEquity");
        Assert.Equal("XAF", equity.GetProperty("currency").GetString());
        await AuthenticationTests.AssertProblem(await Post(admin, id,
            $"accounts/{equity.GetProperty("id").GetGuid()}/archive", new { }), HttpStatusCode.Conflict, "account_in_use");
    }

    [Fact]
    public async Task Pagination_uses_the_returned_cursor_and_rejects_a_stale_revision()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient(Org());
        var id = await ApiKeyTests.CreateOrganisation(admin);
        await Create(admin, id, Wallet("A"));
        var path = PathFor(id, "accounts");
        var page = await Read(await admin.GetAsync(path + "?limit=2", Ct));
        var firstIds = page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        var next = $"{path}?limit=2&after={page.GetProperty("next").GetGuid()}&revision={page.GetProperty("revision").GetInt64()}";
        var second = await Read(await admin.GetAsync(next, Ct));
        Assert.Equal(2, second.GetProperty("items").GetArrayLength());
        Assert.All(second.GetProperty("items").EnumerateArray(), x =>
            Assert.DoesNotContain(x.GetProperty("id").GetGuid(), firstIds));
        await Create(admin, id, Wallet("B"));
        await AuthenticationTests.AssertProblem(await admin.GetAsync(next, Ct),
            HttpStatusCode.Conflict, "stale_revision");
    }

    [Fact]
    public async Task PostgreSQL_enforces_same_tenant_parent_and_a_zero_position_for_archived_wallets()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var first = app.ClerkClient(Org());
        using var second = app.ClerkClient(Org());
        var org = await ApiKeyTests.CreateOrganisation(first);
        var other = await ApiKeyTests.CreateOrganisation(second);
        var group = await Create(first, org, new { code = "BANK", name = "Bank", kind = "group", classification = "asset" });
        await using var db = database.CreateContext();
        db.LedgerAccounts.Add(new LedgerAccount
        {
            OrganisationId = other, Code = "BAD", Name = "Cross-tenant", Kind = "group",
            Classification = "asset", ParentId = group.GetProperty("id").GetGuid()
        });
        var parentError = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(parentError.InnerException).SqlState);
        db.ChangeTracker.Clear();

        var id = (await Create(first, org, Wallet("A"))).GetProperty("id").GetGuid();
        var wallet = await db.LedgerAccounts.SingleAsync(x => x.OrganisationId == org && x.Id == id, Ct);
        wallet.SetPosition(new WalletPosition(-50m, -30m));
        await db.SaveChangesAsync(Ct);
        await AuthenticationTests.AssertProblem(await Post(first, org, $"accounts/{id}/archive", new { }),
            HttpStatusCode.Conflict, "account_in_use");
        wallet.Archived = true;
        var positionError = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal("CK_LedgerAccounts_Position", Assert.IsType<PostgresException>(positionError.InnerException).ConstraintName);
    }
}
