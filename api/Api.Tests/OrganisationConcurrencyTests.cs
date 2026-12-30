using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class OrganisationConcurrencyTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deletion_between_onboarding_check_and_save_cannot_leave_an_active_organisation()
    {
        var id = $"org_{Guid.NewGuid():N}";
        var pause = new PauseCreation();
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var paused = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(pause))));
        using var admin = paused.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(id));
        var create = OrganisationTests.Create(admin);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await using var deleting = new FoundationFactory(database.ConnectionString);
        using var hook = deleting.CreateClient();
        var deletion = ClerkWebhookTests.Send(hook, deleting, ClerkWebhookTests.Delete(id));
        try
        {
            // Wait for either the buggy early deletion commit or the correct database lock wait.
            await WaitForDeleteOrLock(deletion, id);
        }
        finally { pause.Release.TrySetResult(); }
        Assert.Contains((await create).StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.NotFound });
        Assert.Equal(HttpStatusCode.NoContent, (await deletion).StatusCode);
        await using var db = database.CreateContext();
        Assert.True(await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.False(await db.Organisations.AnyAsync(x => x.ClerkOrganisationId == id && x.DisabledAt == null, Ct));
        await AuthenticationTests.AssertProblem(await OrganisationTests.Create(admin), HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData("XAF", 200)]
    [InlineData("USD", 409)]
    public async Task Named_uniqueness_collision_recovers_after_rollback_without_duplicate_audit(string currency, int expected)
    {
        var id = $"org_{Guid.NewGuid():N}";
        var winner = new Organisation
        {
            ClerkOrganisationId = id, BaseCurrency = currency, TimeZone = "Africa/Douala", CreatedAt = DateTimeOffset.UtcNow
        };
        var collision = new InsertBeforeSave(async () =>
        {
            await using var db = database.CreateContext();
            db.Organisations.Add(winner);
            await db.SaveChangesAsync(Ct);
        });
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var raced = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(collision))));
        using var admin = raced.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(id));
        using var result = await OrganisationTests.Create(admin);
        Assert.Equal((HttpStatusCode)expected, result.StatusCode);
        if (expected == 200)
            Assert.Equal(winner.Id, (await result.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        else
            await AuthenticationTests.AssertProblem(result, HttpStatusCode.Conflict, "organisation_conflict");
        await using var verify = database.CreateContext();
        Assert.Equal(1, await verify.Organisations.CountAsync(x => x.ClerkOrganisationId == id, Ct));
        Assert.Empty(await verify.AuditEvents.Where(x => x.OrganisationId == winner.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Unrelated_constraint_error_is_not_misreported_as_an_organisation_conflict()
    {
        var corrupt = new CorruptAudit();
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(corrupt))));
        using var admin = failing.CreateClient();
        var id = $"org_{Guid.NewGuid():N}";
        admin.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(id));
        await AuthenticationTests.AssertProblem(await OrganisationTests.Create(admin), HttpStatusCode.InternalServerError, "internal_error");
        await using var db = database.CreateContext();
        Assert.False(await db.Organisations.AnyAsync(x => x.ClerkOrganisationId == id, Ct));
        using var retry = factory.ClerkClient(id);
        Assert.Equal(HttpStatusCode.Created, (await OrganisationTests.Create(retry)).StatusCode);
    }

    private Task WaitForDeleteOrLock(Task<HttpResponseMessage> deletion, string clerkId) =>
        AdvisoryLockWait.ForRequestOrLock(database.ConnectionString, "organisation:" + clerkId, deletion, Ct);

    private sealed class PauseCreation : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Organisation>().Any(x => x.State == EntityState.Added))
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class InsertBeforeSave(Func<Task> insert) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await insert();
            return result;
        }
    }

    private sealed class CorruptAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            eventData.Context!.ChangeTracker.Entries<AuditEvent>().Single().Entity.Action = new string('x', 101);
            return ValueTask.FromResult(result);
        }
    }
}
