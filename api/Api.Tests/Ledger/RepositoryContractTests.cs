using Api.Ledger;
using Api.Tests.Support;
using Api.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class RepositoryContractTests(PostgresFixture database)
{
    [Fact]
    public async Task Committed_group_revision_and_receipt_are_visible_only_in_the_owning_organisation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var other = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var owner = await ApiKeyTests.CreateOrganisation(admin);
        var outsider = await ApiKeyTests.CreateOrganisation(other);
        var group = new JournalGroup { OrganisationId = owner, Reference = "order", Revision = 1 };
        var key = Guid.NewGuid();
        var now = app.Clock.GetUtcNow();
        await using (var write = app.Services.CreateAsyncScope())
        {
            var store = write.ServiceProvider.GetRequiredService<ILedgerStore>();
            await using var tx = await store.BeginWriteAsync(clerk, ct);
            write.ServiceProvider.GetRequiredService<IJournalRepository>().AddGroup(group);
            store.Record(new LedgerRevision
            {
                OrganisationId = owner, Number = 1, ActorId = "test", Operation = "group.created",
                RecordedAt = now, ChangedIds = [group.Id]
            }, new LedgerReceipt
            {
                OrganisationId = owner, Caller = "test", Key = key, Operation = "group.created",
                Fingerprint = new byte[32], Status = 201, Response = "{}"
            }, new AuditEvent
            {
                OrganisationId = owner, ActorId = "test", Action = "group.created",
                TargetId = group.Id.ToString(), RecordedAt = now
            });
            await tx.CommitAsync(ct);
        }
        await using var read = app.Services.CreateAsyncScope();
        var ledger = read.ServiceProvider.GetRequiredService<ILedgerStore>();
        var groups = read.ServiceProvider.GetRequiredService<IJournalRepository>();
        await using var snapshot = await ledger.BeginSnapshotAsync(ct);
        Assert.Equal(1, await ledger.RevisionAsync(owner, ct));
        Assert.Equal(0, await ledger.RevisionAsync(outsider, ct));
        Assert.NotNull(await ledger.ReceiptAsync(owner, "test", key, ct));
        Assert.Null(await ledger.ReceiptAsync(outsider, "test", key, ct));
        Assert.Equal("order", (await groups.FindGroupAsync(owner, group.Id, ct))?.Reference);
        Assert.Null(await groups.FindGroupAsync(outsider, group.Id, ct));
        Assert.Empty((await groups.ListGroupsAsync(owner, 0, null, null, null, null, 10, ct))!);
        await snapshot.CommitAsync(ct);
    }

    [Fact]
    public async Task Cancelled_key_creation_cannot_be_flushed_by_a_later_ledger_commit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        await using var scope = app.Services.CreateAsyncScope();
        var keys = scope.ServiceProvider.GetRequiredService<IApiKeyRepository>();
        var store = scope.ServiceProvider.GetRequiredService<ILedgerStore>();
        var key = new ApiKey
        {
            OrganisationId = id, Name = "cancelled", SecretHash = new byte[32],
            Scopes = ["financial:read"], CreatedBy = "test", CreatedAt = app.Clock.GetUtcNow()
        };
        var audit = new AuditEvent
        {
            OrganisationId = id, ActorId = "test", Action = "key.created",
            TargetId = key.Id.ToString(), RecordedAt = key.CreatedAt
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            keys.CreateAsync(key, audit, new CancellationToken(true)));
        await using (var transaction = await store.BeginWriteAsync(clerk, ct))
            await transaction.CommitAsync(ct);
        Assert.Empty(await keys.ListAsync(id, ct));
    }

    [Fact]
    public async Task Abandoned_writes_are_not_visible_or_flushed_by_a_later_transaction()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var id = await ApiKeyTests.CreateOrganisation(admin);
        await using var scope = app.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ILedgerStore>();
        var groups = scope.ServiceProvider.GetRequiredService<IJournalRepository>();
        var pending = new JournalGroup { OrganisationId = id, Reference = "pending", Revision = 1 };
        await using (var transaction = await store.BeginWriteAsync(clerk, ct))
        {
            groups.AddGroup(pending);
        }
        await using (var transaction = await store.BeginWriteAsync(clerk, ct))
        {
            await transaction.CommitAsync(ct);
        }
        Assert.Null(await groups.FindGroupAsync(id, pending.Id, ct));
        Assert.Equal(0, await store.RevisionAsync(id, ct));
    }
}
