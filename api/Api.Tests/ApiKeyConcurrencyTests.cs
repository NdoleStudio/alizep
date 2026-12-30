using System.Net;
using System.Net.Http.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class ApiKeyConcurrencyTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Revocation_or_deletion_during_directory_lookup_cannot_authenticate_stale_key(bool delete)
    {
        var clerkId = $"org_{Guid.NewGuid():N}";
        await using var owner = new FoundationFactory(database.ConnectionString);
        await using var checking = new FoundationFactory(database.ConnectionString);
        using var admin = owner.ClerkClient(clerkId);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var key = await ApiKeyTests.Create(admin, id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checking.Directory.BeforeResponse = async (_, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
        };
        using var reader = ApiKeyTests.KeyClient(checking, key.Token);
        var read = reader.GetAsync($"/v1/organisations/{id}", Ct);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            using var response = delete
                ? await ClerkWebhookTests.Send(admin, owner, ClerkWebhookTests.Delete(clerkId))
                : await admin.DeleteAsync($"/v1/organisations/{id}/api-keys/{key.Key.Id}", Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        finally { release.TrySetResult(); }
        await AuthenticationTests.AssertProblem(await read, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deletion_waits_for_in_flight_key_mutation_and_its_audit(bool revoke)
    {
        var clerkId = $"org_{Guid.NewGuid():N}";
        var pause = new PauseKeyAudit(revoke ? "key.revoked" : "key.created");
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var key = revoke ? await ApiKeyTests.Create(admin, id) : null;
        await using var paused = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(pause))));
        using var mutator = paused.CreateClient();
        mutator.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(clerkId));
        var mutation = revoke
            ? mutator.DeleteAsync($"/v1/organisations/{id}/api-keys/{key!.Key.Id}", Ct)
            : mutator.PostAsJsonAsync($"/v1/organisations/{id}/api-keys",
                new { name = "concurrent", scopes = new[] { "financial:read" } }, Ct);
        await using var deleting = new FoundationFactory(database.ConnectionString);
        using var hook = deleting.CreateClient();
        Task<HttpResponseMessage>? deletion = null;
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            deletion = ClerkWebhookTests.Send(hook, deleting, ClerkWebhookTests.Delete(clerkId));
            await WaitForDeleteOrLock(deletion, clerkId);
            Assert.False(deletion.IsCompleted, "Deletion must wait for the key mutation lifecycle lock.");
        }
        finally { pause.Release.TrySetResult(); }
        using var result = await mutation;
        Assert.Equal(revoke ? HttpStatusCode.NoContent : HttpStatusCode.Created, result.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await deletion!).StatusCode);
        var token = revoke ? key!.Token : (await result.Content.ReadFromJsonAsync<ApiKeyTests.CreatedKey>(Ct))!.Token;
        using var reader = ApiKeyTests.KeyClient(factory, token);
        await AuthenticationTests.AssertProblem(await reader.GetAsync($"/v1/organisations/{id}", Ct),
            HttpStatusCode.Unauthorized, "unauthenticated");
        await using var db = database.CreateContext();
        Assert.NotNull((await db.Organisations.SingleAsync(x => x.Id == id, Ct)).DisabledAt);
        Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.OrganisationId == id
            && x.Action == (revoke ? "key.revoked" : "key.created"), Ct));
    }

    [Fact]
    public async Task Deletion_committed_while_creation_waits_for_lock_prevents_key_and_audit()
    {
        var clerkId = $"org_{Guid.NewGuid():N}";
        await using var factory = new FoundationFactory(database.ConnectionString);
        using var admin = factory.ClerkClient(clerkId);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", "organisation:" + clerkId);
            await command.ExecuteNonQueryAsync(Ct);
        }
        var creation = admin.PostAsJsonAsync($"/v1/organisations/{id}/api-keys",
            new { name = "too late", scopes = new[] { "financial:read" } }, Ct);
        await WaitForDeleteOrLock(creation, clerkId);
        Assert.False(creation.IsCompleted);
        // Represent the deletion transaction already owning the lifecycle lock.
        await using (var command = new NpgsqlCommand(
            """INSERT INTO "ClerkDeletions" ("ClerkOrganisationId", "RecordedAt") VALUES (@id, now())""",
            connection, transaction))
        {
            command.Parameters.AddWithValue("id", clerkId);
            await command.ExecuteNonQueryAsync(Ct);
        }
        await transaction.CommitAsync(Ct);
        await AuthenticationTests.AssertProblem(await creation, HttpStatusCode.NotFound, "not_found");
        await using var db = database.CreateContext();
        Assert.False(await db.ApiKeys.AnyAsync(x => x.OrganisationId == id, Ct));
        Assert.False(await db.AuditEvents.AnyAsync(x => x.OrganisationId == id && x.Action == "key.created", Ct));
    }

    private Task WaitForDeleteOrLock(Task<HttpResponseMessage> request, string clerkId) =>
        AdvisoryLockWait.ForRequestOrLock(database.ConnectionString, "organisation:" + clerkId, request, Ct);

    private sealed class PauseKeyAudit(string action) : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditEvent>().Any(x => x.Entity.Action == action))
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
