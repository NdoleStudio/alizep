using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Data.Common;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class ClerkWebhookTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string NewOrg() => $"org_{Guid.NewGuid():N}";

    [Fact]
    public async Task Verified_deletion_overrides_fresh_cache_and_disables_without_removing_data()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(id);
        using var created = await OrganisationTests.Create(admin);
        var local = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var anonymous = factory.CreateClient();
        var message = $"msg_{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.NoContent, (await Send(anonymous, factory, Delete(id), message)).StatusCode);
        factory.Directory.Outage = true;
        foreach (var path in new[] { "/v1/organisations/current", $"/v1/organisations/{local}" })
            await AuthenticationTests.AssertProblem(await admin.GetAsync(path, Ct), HttpStatusCode.NotFound, "not_found");
        await AuthenticationTests.AssertProblem(await OrganisationTests.Create(admin), HttpStatusCode.NotFound, "not_found");
        await using var db = database.CreateContext();
        Assert.NotNull((await db.Organisations.SingleAsync(x => x.Id == local, Ct)).DisabledAt);
        Assert.True(await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.Equal("organization.deleted", (await db.WebhookReceipts.SingleAsync(x => x.Id == message, Ct)).EventType);
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.OrganisationId == local, Ct));
        Assert.Equal(1, factory.Directory.Calls[id]);
    }

    [Fact]
    public async Task Deletion_before_onboarding_and_stale_updates_never_resurrect()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, factory, Delete(id))).StatusCode);
        foreach (var type in new[] { "organization.created", "organization.updated", "organizationMembership.created" })
            Assert.Equal(HttpStatusCode.NoContent, (await Send(client, factory,
                JsonSerializer.Serialize(new { type, data = new { id, name = "ignored" } }))).StatusCode);
        using var admin = factory.ClerkClient(id);
        await AuthenticationTests.AssertProblem(await OrganisationTests.Create(admin), HttpStatusCode.NotFound, "not_found");
        await using var db = database.CreateContext();
        Assert.False(await db.Organisations.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.Empty(factory.Directory.Calls);
    }

    [Fact]
    public async Task Duplicate_messages_and_distinct_deletions_are_idempotent_across_instances()
    {
        var id = NewOrg();
        var message = $"msg_{Guid.NewGuid():N}";
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        using var a = first.CreateClient();
        using var b = second.CreateClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            Send(i % 2 == 0 ? a : b, i % 2 == 0 ? first : second, Delete(id), message)));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        await using var before = database.CreateContext();
        var timestamp = (await before.ClerkDeletions.SingleAsync(x => x.ClerkOrganisationId == id, Ct)).RecordedAt;
        var otherMessage = $"msg_{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.NoContent, (await Send(a, first, Delete(id), otherMessage)).StatusCode);
        await using var after = database.CreateContext();
        Assert.Equal(timestamp, (await after.ClerkDeletions.SingleAsync(x => x.ClerkOrganisationId == id, Ct)).RecordedAt);
        Assert.Equal(1, await after.WebhookReceipts.CountAsync(x => x.Id == message, Ct));
        Assert.True(await after.WebhookReceipts.AnyAsync(x => x.Id == otherMessage, Ct));
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("missing")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("tampered")]
    [InlineData("duplicate-header")]
    public async Task Unverified_payload_has_no_durable_effects(string mode)
    {
        var id = NewOrg();
        var message = $"msg_{Guid.NewGuid():N}";
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var request = Signed(factory, Delete(id), message,
            mode == "expired" ? DateTimeOffset.UtcNow.AddMinutes(-10)
            : mode == "future" ? DateTimeOffset.UtcNow.AddMinutes(10) : null);
        if (mode is "bad" or "missing")
        {
            request.Headers.Remove("svix-signature");
            if (mode == "bad")
                request.Headers.Add("svix-signature", "v1,invalid");
        }
        if (mode == "tampered")
            request.Content = new StringContent(Delete(NewOrg()), Encoding.UTF8, "application/json");
        if (mode == "duplicate-header")
            request.Headers.Add("svix-id", "another-message");
        await AuthenticationTests.AssertProblem(await client.SendAsync(request, Ct), HttpStatusCode.BadRequest, "invalid_request");
        await using var db = database.CreateContext();
        Assert.False(await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.False(await db.WebhookReceipts.AnyAsync(x => x.Id == message, Ct));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"type\":\"organization.deleted\",\"data\":{}}")]
    [InlineData("{\"type\":\"organization.deleted\",\"data\":{\"id\":\"\"}}")]
    [InlineData("{\"type\":\"organization.deleted\",\"data\":{\"id\":123}}")]
    [InlineData("{\"type\":\"organization.deleted\",\"data\":{\"id\":\"org_x\",\"deleted\":false}}")]
    [InlineData("{\"type\":\"organization.deleted\",\"type\":\"organization.updated\",\"data\":{\"id\":\"org_x\"}}")]
    public async Task Signed_malformed_payload_is_rejected_without_receipt(string body)
    {
        var message = $"msg_{Guid.NewGuid():N}";
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        await AuthenticationTests.AssertProblem(await Send(client, factory, body, message),
            HttpStatusCode.BadRequest, "invalid_request");
        await using var db = database.CreateContext();
        Assert.False(await db.WebhookReceipts.AnyAsync(x => x.Id == message, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Raw_body_limit_is_enforced_with_or_without_content_length(bool unknownLength)
    {
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var body = new string('x', 1024 * 1024 + 1);
        using var request = Signed(factory, body);
        if (unknownLength)
            request.Content = new UnknownLengthContent(Encoding.UTF8.GetBytes(body));
        await AuthenticationTests.AssertProblem(await client.SendAsync(request, Ct),
            HttpStatusCode.RequestEntityTooLarge, "invalid_request");
    }

    [Fact]
    public async Task Failure_before_commit_rolls_back_all_effects_and_same_message_can_retry()
    {
        var id = NewOrg();
        var message = $"msg_{Guid.NewGuid():N}";
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(id);
        Assert.Equal(HttpStatusCode.Created, (await OrganisationTests.Create(admin)).StatusCode);
        var failure = new FailCommitOnce();
        await using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(failure))));
        using var client = failing.CreateClient();
        await AuthenticationTests.AssertProblem(await Send(client, factory, Delete(id), message),
            HttpStatusCode.InternalServerError, "internal_error");
        await using (var db = database.CreateContext())
        {
            Assert.False(await db.WebhookReceipts.AnyAsync(x => x.Id == message, Ct));
            Assert.False(await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
            Assert.Null((await db.Organisations.SingleAsync(x => x.ClerkOrganisationId == id, Ct)).DisabledAt);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, factory, Delete(id), message)).StatusCode);
        await using var committed = database.CreateContext();
        Assert.True(await committed.WebhookReceipts.AnyAsync(x => x.Id == message, Ct));
        Assert.True(await committed.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.NotNull((await committed.Organisations.SingleAsync(x => x.ClerkOrganisationId == id, Ct)).DisabledAt);
    }

    [Fact]
    public async Task Deletion_during_directory_lookup_prevents_onboarding()
    {
        var id = NewOrg();
        await using var factory = new FoundationFactory(database.ConnectionString);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Directory.BeforeResponse = async (_, ct) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
        };
        using var admin = factory.ClerkClient(id);
        var create = OrganisationTests.Create(admin);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        using var client = factory.CreateClient();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Send(client, factory, Delete(id))).StatusCode);
        }
        finally { release.SetResult(); }
        await AuthenticationTests.AssertProblem(await create, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Verified_minimal_deleted_object_is_sufficient_and_replay_still_requires_signature()
    {
        var id = NewOrg();
        var message = $"msg_{Guid.NewGuid():N}";
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var body = JsonSerializer.Serialize(new { type = "organization.deleted", data = new { id } });
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, factory, body, message)).StatusCode);
        using var request = Signed(factory, body, message);
        request.Headers.Remove("svix-signature");
        request.Headers.Add("svix-signature", "v1,invalid");
        await AuthenticationTests.AssertProblem(await client.SendAsync(request, Ct), HttpStatusCode.BadRequest, "invalid_request");
        await using var db = database.CreateContext();
        Assert.True(await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.Equal(1, await db.WebhookReceipts.CountAsync(x => x.Id == message, Ct));
    }

    [Fact]
    public async Task Payload_and_signature_are_not_logged_on_verification_or_database_failure()
    {
        using var logs = new CapturedLogs();
        var failure = new SensitiveFailure();
        await using var foundation = new FoundationFactory(database.ConnectionString);
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(logs);
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(failure));
        }));
        using var client = factory.CreateClient();
        var body = JsonSerializer.Serialize(new
        {
            type = "organization.deleted", data = new { id = NewOrg(), secret = SensitiveFailure.Marker }
        });
        using var valid = Signed(foundation, body);
        var signature = valid.Headers.GetValues("svix-signature").Single();
        using var response = await client.SendAsync(valid, Ct);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.InternalServerError, "internal_error");
        using var invalid = Signed(foundation, body);
        invalid.Headers.Remove("svix-signature");
        invalid.Headers.Add("svix-signature", "v1," + SensitiveFailure.Marker);
        await AuthenticationTests.AssertProblem(await client.SendAsync(invalid, Ct), HttpStatusCode.BadRequest, "invalid_request");
        Assert.DoesNotContain(logs.Messages, message => message.Contains(SensitiveFailure.Marker)
            || message.Contains(signature) || message.Contains(foundation.WebhookSecret)
            || message.Contains("sk_test_foundation_not_a_credential"));
    }

    private sealed class SensitiveFailure : DbCommandInterceptor
    {
        public const string Marker = "sensitive-webhook-payload-must-never-be-logged";
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO", StringComparison.Ordinal))
                throw new InvalidOperationException(Marker);
            return ValueTask.FromResult(result);
        }
    }

    internal static string Delete(string id) =>
        JsonSerializer.Serialize(new { type = "organization.deleted", data = new { id, @object = "organization", deleted = true } });

    internal static Task<HttpResponseMessage> Send(HttpClient client, FoundationFactory factory,
        string body, string? id = null) => client.SendAsync(Signed(factory, body, id), Ct);

    internal static HttpRequestMessage Signed(FoundationFactory factory, string body, string? id = null,
        DateTimeOffset? timestamp = null)
    {
        id ??= $"msg_{Guid.NewGuid():N}";
        timestamp ??= DateTimeOffset.UtcNow;
        var request = new HttpRequestMessage(HttpMethod.Post, "/internal/clerk/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("svix-id", id);
        request.Headers.Add("svix-timestamp", timestamp.Value.ToUnixTimeSeconds().ToString());
        request.Headers.Add("svix-signature", new Svix.Webhook(factory.WebhookSecret).Sign(id, timestamp.Value, body));
        return request;
    }

    private sealed class FailCommitOnce : DbTransactionInterceptor
    {
        private int remaining = 1;
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref remaining, 0) == 1)
                throw new InvalidOperationException("Synthetic failure before commit");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
