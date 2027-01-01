using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Data;
using Api.Ledger;
using Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class JournalPostingTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Start = "2026-10-01T00:00:00Z";
    private const string Later = "2026-10-02T00:00:00Z";

    [Fact]
    public async Task Forward_commit_between_preparation_and_publication_invalidates_insert_without_partial_writes()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var wallet = await Account(admin, root, "BANK", "wallet", "asset", "XAF");
        var sales = await Account(admin, root, "SALES", "category", "income");
        var sale = new { kind = "collection", effectiveAt = Later, walletId = wallet, categoryId = sales, amount = "10" };
        await Read(await Post(admin, root + "/groups", new { reference = "first", journals = new[] { sale } }), HttpStatusCode.Created);
        var pause = new PauseBeforeWrite();
        await using var delayed = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(pause))));
        using var writer = delayed.CreateClient();
        writer.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var request = new { reference = "historical", journals = new[] { sale with { effectiveAt = Start, amount = "3" } } };
        var route = root + "/groups?replay=true";
        var key = Guid.NewGuid();
        var pending = Post(writer, route, request, key);
        try
        {
            await pause.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await Read(await Post(admin, root + "/groups", new { reference = "second", journals = new[] { sale } }), HttpStatusCode.Created);
        }
        finally
        {
            pause.Release.TrySetResult();
        }
        await AuthenticationTests.AssertProblem(await pending, HttpStatusCode.Conflict, "stale_revision");
        await using var db = database.CreateContext();
        Assert.False(await db.JournalGroups.AnyAsync(x => x.OrganisationId == org && x.Reference == "historical", Ct));
        Assert.False(await db.LedgerReceipts.AnyAsync(x => x.OrganisationId == org && x.Key == key, Ct));
        Assert.Equal(2, await db.JournalValuations.CountAsync(x => x.OrganisationId == org, Ct));
        Assert.Equal("20.00", (await Read(await admin.GetAsync(root + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
        await Read(await Post(admin, route, request, key), HttpStatusCode.Created);
        Assert.Equal("23.00", (await Read(await admin.GetAsync(root + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
        Assert.Equal(3, await db.Journals.Where(x => x.OrganisationId == org).Select(x => x.Sequence).Distinct().CountAsync(Ct));
    }

    private sealed class PauseBeforeWrite : DbCommandInterceptor
    {
        public TaskCompletionSource Prepared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
            {
                Prepared.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task Backdated_refund_preserves_group_identity_and_consumes_the_refundable_quantity_once()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var wallet = await Account(admin, root, "BANK", "wallet", "asset", "XAF");
        var income = await Account(admin, root, "SALES", "category", "income");
        var sale = new { kind = "collection", effectiveAt = Start, walletId = wallet, categoryId = income, amount = "10" };
        var group = await Read(await Post(admin, root + "/groups", new
        {
            reference = "sale", source = "bank", journals = new[] { sale, sale with { effectiveAt = Later } }
        }), HttpStatusCode.Created);
        var groupId = group.GetProperty("id").GetGuid();
        var original = group.GetProperty("journals")[0].GetGuid();
        var path = $"{root}/groups/{groupId}/journals";
        var refund = new { kind = "customerRefund", effectiveAt = "2026-10-01T12:00:00Z",
            walletId = wallet, amount = "6", refundOf = original, externalId = "refund-1" };
        await AuthenticationTests.AssertProblem(await Post(admin, path, refund), HttpStatusCode.Conflict, "replay_required");
        var key = Guid.NewGuid();
        var replay = path + "?replay=true";
        var response = await Post(admin, replay, refund, key);
        var location = response.Headers.Location;
        var receipt = await Read(response, HttpStatusCode.Created);
        Assert.Equal(groupId, receipt.GetProperty("id").GetGuid());
        var inserted = Assert.Single(receipt.GetProperty("journals").EnumerateArray()).GetGuid();
        Assert.Equal($"{root}/journals/{inserted}", location?.ToString());
        Assert.Equal(receipt.GetRawText(), (await Read(await Post(admin, replay, refund, key), HttpStatusCode.Created)).GetRawText());
        var detail = await Read(await admin.GetAsync($"{root}/journals/{inserted}", Ct));
        Assert.Equal("bank", detail.GetProperty("source").GetString());
        Assert.Equal(original, detail.GetProperty("facts").GetProperty("refundOf").GetGuid());
        await AuthenticationTests.AssertProblem(await Post(admin, replay, refund with { externalId = "refund-2", amount = "5" }),
            HttpStatusCode.Conflict, "refund_exceeds_original");
        Assert.Equal("14.00", (await Read(await admin.GetAsync(root + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Historical_group_revalues_later_spending_once_and_preserves_original_revision()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{id}";
        var wallet = await Account(admin, root, "PROVIDER", "wallet", "asset", "NGN");
        var cost = await Account(admin, root, "COST", "category", "expense");
        var group = await Read(await Post(admin, root + "/groups", new
        {
            reference = "later",
            journals = new[] { new { kind = "expense", effectiveAt = Later, walletId = wallet,
                categoryId = cost, amount = "20", rate = "0.6" } }
        }), HttpStatusCode.Created);
        var path = root + "/journals/" + group.GetProperty("journals")[0].GetGuid();
        var original = await Read(await admin.GetAsync(path, Ct));
        var request = new
        {
            reference = "earlier", source = "bank", externalId = "funds",
            journals = new[] { new { kind = "openingFunds", effectiveAt = Start, walletId = wallet,
                amount = "100", baseValue = "50", externalId = "opening" } }
        };
        var key = Guid.NewGuid();
        var insert = root + "/groups?replay=true";
        var response = await Read(await Post(admin, insert, request, key), HttpStatusCode.Created);
        Assert.Equal(response.GetRawText(), (await Read(await Post(admin, insert, request, key), HttpStatusCode.Created)).GetRawText());
        await AuthenticationTests.AssertProblem(await Post(admin, root + "/groups", request, key),
            HttpStatusCode.Conflict, "idempotency_conflict");
        await AuthenticationTests.AssertProblem(await Post(admin, insert, request), HttpStatusCode.Conflict, "external_id_exists");
        var restated = await Read(await admin.GetAsync(path, Ct));
        AssertEntries(restated, ["-10.00", "12.00", "-2.00"]);
        Assert.Equal(original.GetProperty("version").GetInt64(), restated.GetProperty("version").GetInt64());
        Assert.Equal(original.GetRawText(), (await Read(await admin.GetAsync(path + "?revision=" + group.GetProperty("revision"), Ct))).GetRawText());
        var position = await Read(await admin.GetAsync(root + "/accounts/" + wallet, Ct));
        Assert.Equal("80.00", position.GetProperty("native").GetString());
        Assert.Equal("40.00", position.GetProperty("book").GetString());
    }

    [Fact]
    public async Task Rehearsal_wallet_export_uses_pinned_active_entries_and_exclusive_cutoffs()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var wallet = await Account(admin, root, "CASH", "wallet", "asset", "NGN");
        var cost = await Account(admin, root, "COST", "category", "expense");
        var opening = new { kind = "openingFunds", effectiveAt = Start, walletId = wallet, amount = "100.25", baseValue = "50.12" };
        var group = await Read(await Post(admin, root + "/groups", new
        {
            reference = "rehearsal",
            journals = new object[]
            {
                opening,
                new { kind = "expense", effectiveAt = Later, walletId = wallet, categoryId = cost, amount = "10.01", rate = "0.6" }
            }
        }), HttpStatusCode.Created);
        var original = group.GetProperty("revision").GetInt64();
        var expense = root + "/journals/" + group.GetProperty("journals")[1].GetGuid();
        var booked = await Read(await admin.GetAsync(expense, Ct));
        var replay = await Read(await Post(admin, root + "/corrections", new
        {
            reason = "Correct opening book value",
            changes = new[] { new { journalId = group.GetProperty("journals")[0].GetGuid(), expectedVersion = original,
                replacement = opening with { baseValue = "70.12" } } }
        }));
        var revalued = replay.GetProperty("revision").GetInt64();
        var updated = await Read(await admin.GetAsync(expense, Ct));
        Assert.Equal(original, updated.GetProperty("version").GetInt64());
        Assert.Equal(revalued, updated.GetProperty("revision").GetInt64());
        Assert.NotEqual(booked.GetProperty("entries")[0].GetProperty("book").GetString(),
            updated.GetProperty("entries")[0].GetProperty("book").GetString());
        var correction = await Read(await Post(admin, root + "/corrections", new
        {
            reason = "duplicate",
            changes = new[] { new { journalId = group.GetProperty("journals")[1].GetGuid(), expectedVersion = original, @void = true } }
        }));
        var current = correction.GetProperty("revision").GetInt64();
        var zeroWallet = await Account(admin, root, "ZERO", "wallet", "asset", "XAF");
        var sales = await Account(admin, root, "SALES", "category", "income");
        var zero = new
        {
            kind = "collection", effectiveAt = Start, walletId = zeroWallet, categoryId = sales, amount = "1", rate = (string?)null,
            fees = new[] { new { categoryId = cost, amount = "1" } }
        };
        var zeroGroup = await Read(await Post(admin, root + "/groups", new
        {
            reference = "fees equal gross",
            journals = new object[] { zero, zero with { walletId = wallet, effectiveAt = Later, rate = "0.6" } }
        }), HttpStatusCode.Created);
        var zeroRevision = zeroGroup.GetProperty("revision").GetInt64();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction);
        await readOnly.ExecuteNonQueryAsync(Ct);
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "target-wallets.sql"), Ct);
        async Task<List<JsonElement>> Export(Guid organisationId, long revision, string? query = null, Guid? account = null)
        {
            var scope = JsonSerializer.Serialize(new
            {
                wallets = new[] { new { organisationId, walletId = account ?? wallet, revision = revision.ToString() } },
                cutoffs = new[] { Later, "2026-10-03T00:00:00.000Z" }
            });
            await using var configure = new NpgsqlCommand("SELECT set_config('alizep.scope', @scope, true)", connection, transaction);
            configure.Parameters.AddWithValue("scope", scope);
            await configure.ExecuteScalarAsync(Ct);
            await using var export = new NpgsqlCommand(query ?? sql, connection, transaction);
            await using var reader = await export.ExecuteReaderAsync(Ct);
            var rows = new List<JsonElement>();
            while (await reader.ReadAsync(Ct)) rows.Add(JsonSerializer.Deserialize<JsonElement>(reader.GetString(0)));
            return rows;
        }
        var before = await Export(org, original);
        Assert.Equal(2, before.Count);
        Assert.Equal(Later, before[0].GetProperty("until").GetString());
        Assert.Equal("100.25", before[0].GetProperty("balance").GetString());
        Assert.Equal("10.01", before[1].GetProperty("withdrawals").GetString());
        Assert.Equal("90.24", before[1].GetProperty("balance").GetString());
        var repriced = await Export(org, revalued);
        Assert.Equal("NGN", repriced[1].GetProperty("currency").GetString());
        Assert.Equal("100.25", repriced[1].GetProperty("deposits").GetString());
        Assert.Equal("10.01", repriced[1].GetProperty("withdrawals").GetString());
        Assert.Equal("90.24", repriced[1].GetProperty("balance").GetString());
        var after = await Export(org, current);
        Assert.Equal("0.00", after[1].GetProperty("withdrawals").GetString());
        Assert.Equal("100.25", after[1].GetProperty("deposits").GetString());
        Assert.Equal(current.ToString(), after[1].GetProperty("revision").GetString());
        Assert.Empty(await Export(org, zeroRevision + 1));
        Assert.Empty(await Export(Guid.NewGuid(), original));
        var checkpoints = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "target-checkpoints.sql"), Ct);
        var history = await Export(org, current, checkpoints);
        Assert.Equal(3, history.Count);
        Assert.All(history, row => Assert.Equal("match", row.GetProperty("status").GetString()));
        Assert.Equal("100.25", history[2].GetProperty("computedNative").GetString());
        Assert.Equal("70.12", history[2].GetProperty("computedBook").GetString());
        Assert.NotEqual(history[0].GetProperty("computedBook").GetString(), history[1].GetProperty("computedBook").GetString());
        Assert.Single(await Export(org, original, checkpoints));
        Assert.Equal("no_checkpoint", Assert.Single(await Export(org, original - 1, checkpoints)).GetProperty("status").GetString());
        Assert.Equal("invalid_scope", Assert.Single(await Export(Guid.NewGuid(), current, checkpoints)).GetProperty("status").GetString());
        Assert.Equal("invalid_scope", Assert.Single(await Export(org, zeroRevision + 1, checkpoints)).GetProperty("status").GetString());
        var firstZero = Assert.Single(await Export(org, zeroRevision, checkpoints, zeroWallet));
        Assert.Equal("match", firstZero.GetProperty("status").GetString());
        Assert.Equal("0.00", firstZero.GetProperty("computedNative").GetString());
        Assert.Equal("0.00", firstZero.GetProperty("computedBook").GetString());
        var laterZero = (await Export(org, zeroRevision, checkpoints))[^1];
        Assert.Equal("match", laterZero.GetProperty("status").GetString());
        Assert.Equal(DateTimeOffset.Parse(Later), laterZero.GetProperty("computedThrough").GetDateTimeOffset());
        await using var db = database.CreateContext();
        await db.WalletCheckpoints.Where(x => x.OrganisationId == org && x.Revision == revalued)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Book, x => x.Book + 1), Ct);
        var drift = await Export(org, current, checkpoints);
        Assert.Equal("mismatch", drift[1].GetProperty("status").GetString());
        Assert.Equal("match", drift[2].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Offline_sale_proposal_replays_once_and_reconciles_to_published_profit()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var accounts = new[]
        {
            await Account(admin, root, "COLLECTIONS", "wallet", "asset", "XAF"),
            await Account(admin, root, "PROVIDER", "wallet", "asset", "XAF"),
            await Account(admin, root, "SALES", "category", "income"),
            await Account(admin, root, "PROCESSOR", "category", "expense"),
            await Account(admin, root, "COST", "category", "expense"),
            await Account(admin, root, "FULFILMENT", "category", "expense")
        };
        var fixture = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sale.json"), Ct);
        for (var index = 0; index < accounts.Length; index++)
            fixture = fixture.Replace($"00000000-0000-4000-8000-{index + 2:D12}", accounts[index].ToString(), StringComparison.Ordinal);
        var proposal = JsonSerializer.Deserialize<JsonElement>(fixture);
        var key = Guid.NewGuid();
        var receipt = await Read(await Post(admin, root + "/groups", proposal, key), HttpStatusCode.Created);
        Assert.Equal(receipt.GetRawText(), (await Read(await Post(admin, root + "/groups", proposal, key),
            HttpStatusCode.Created)).GetRawText());
        await AuthenticationTests.AssertProblem(await Post(admin, root + "/groups", proposal), HttpStatusCode.Conflict, "external_id_exists");
        var duplicateProvider = System.Text.Json.Nodes.JsonNode.Parse(fixture)!;
        duplicateProvider["externalId"] = "another-group";
        duplicateProvider["journals"]![0]!["externalId"] = "another-collection";
        var conflict = await Read(await Post(admin, root + "/groups", duplicateProvider), HttpStatusCode.Conflict);
        Assert.Equal("external_id_exists", conflict.GetProperty("code").GetString());
        Assert.Contains("journals[1].externalId", conflict.GetProperty("detail").GetString());
        var provider = await Read(await admin.GetAsync(root + "/journals/" + receipt.GetProperty("journals")[1], Ct));
        Assert.Equal("line-5", provider.GetProperty("entries")[0].GetProperty("statementReference").GetString());
        Assert.Equal("line-7", provider.GetProperty("entries")[2].GetProperty("statementReference").GetString());
        var report = root + "/reports/daily-movements";
        await Read(await Post(admin, report, new { date = "2026-10-01" }), HttpStatusCode.Created);
        var day = await Read(await admin.GetAsync(report + "?date=2026-10-01", Ct));
        Assert.Equal("68.00", day.GetProperty("operating").GetProperty("profit").GetString());
        var movements = day.GetProperty("items").EnumerateArray().ToDictionary(x => x.GetProperty("accountId").GetGuid());
        Assert.Equal("7138.00", movements[accounts[0]].GetProperty("nativeNet").GetString());
        Assert.Equal("-7070.00", movements[accounts[1]].GetProperty("nativeNet").GetString());
        await using var db = database.CreateContext();
        Assert.Equal(2, await db.Journals.CountAsync(x => x.OrganisationId == org, Ct));
        Assert.Equal(7, await db.JournalEntries.CountAsync(x => x.OrganisationId == org, Ct));
    }

    [Fact]
    public async Task Order_groups_two_balanced_journals_and_updates_both_wallets()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var collections = await Account(admin, path, "COLLECTIONS", "wallet", "asset", "XAF");
        var provider = await Account(admin, path, "PROVIDER", "wallet", "asset", "XAF");
        var sales = await Account(admin, path, "SALES", "category", "income", role: "sales");
        var cost = await Account(admin, path, "COST", "category", "expense", role: "costOfGoods");
        var processor = await Account(admin, path, "PROCESSOR", "category", "expense", role: "processorFee");
        var fulfilment = await Account(admin, path, "FULFILMENT", "category", "expense", role: "fulfilmentFee");
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "sale-7210",
            journals = new object[]
            {
                new { kind = "collection", effectiveAt = Start, walletId = collections, categoryId = sales,
                    amount = "7210", fees = new[] { new { categoryId = processor, amount = "72" } } },
                new { kind = "expense", effectiveAt = Later, walletId = provider, categoryId = cost,
                    amount = "7000", fees = new[] { new { categoryId = fulfilment, amount = "70", statementReference = "fee" } } }
            }
        }), HttpStatusCode.Created);
        var first = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[0].GetGuid(), Ct));
        var second = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[1].GetGuid(), Ct));
        AssertEntries(first, ["7138.00", "72.00", "-7210.00"]);
        AssertEntries(second, ["-7000.00", "7000.00", "-70.00", "70.00"]);
        Assert.Equal("7138.00", (await Read(await admin.GetAsync(path + "/accounts/" + collections, Ct))).GetProperty("native").GetString());
        Assert.Equal("-7070.00", (await Read(await admin.GetAsync(path + "/accounts/" + provider, Ct))).GetProperty("book").GetString());
        var detail = await Read(await admin.GetAsync(path + "/groups/" + group.GetProperty("id").GetGuid(), Ct));
        Assert.Equal("sale-7210", detail.GetProperty("reference").GetString());
        Assert.Equal(2, detail.GetProperty("journals").GetArrayLength());
    }

    [Fact]
    public async Task Voiding_the_only_wallet_activity_allows_a_new_opening_and_rejects_cross_tenant_ids()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        using var other = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var foreign = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(other)}";
        var wallet = await Account(admin, path, "BANK", "wallet", "asset", "XAF");
        var input = new { reference = "original", journals = new[] {
            new { kind = "openingFunds", effectiveAt = Later, walletId = wallet, amount = "100" } } };
        var group = await Read(await Post(admin, path + "/groups", input), HttpStatusCode.Created);
        var change = new { reason = "Duplicate", changes = new[] { new {
            journalId = group.GetProperty("journals")[0].GetGuid(), expectedVersion = group.GetProperty("revision").GetInt64(), @void = true } } };
        await AuthenticationTests.AssertProblem(await Post(other, foreign + "/corrections", change), HttpStatusCode.NotFound, "not_found");
        await Read(await Post(admin, path + "/corrections", change));
        Assert.Equal("0.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
        await Read(await Post(admin, path + "/groups", input), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Opening_book_correction_stops_at_depletion_without_overwriting_a_later_pool()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var wallet = await Account(admin, root, "BANK", "wallet", "asset", "NGN");
        var cost = await Account(admin, root, "COST", "category", "expense");
        var income = await Account(admin, root, "SALES", "category", "income");
        var opening = new { kind = "openingFunds", walletId = wallet, effectiveAt = Start, amount = "100", baseValue = "50" };
        var group = await Read(await Post(admin, root + "/groups", new
        {
            reference = "deplete",
            journals = new object[] { opening, new { kind = "expense", walletId = wallet, categoryId = cost,
                effectiveAt = Later, amount = "100", rate = "0.6" } }
        }), HttpStatusCode.Created);
        var refill = new { kind = "collection", walletId = wallet, categoryId = income, effectiveAt = Later, amount = "1", rate = "0.4" };
        for (var i = 0; i < 20; i++)
        {
            using var writer = app.ClerkClient(clerk);
            await Read(await Post(writer, root + "/groups", new { reference = $"new-{i}",
                journals = Enumerable.Repeat(refill, 50).ToArray() }), HttpStatusCode.Created);
        }
        using var fresh = app.ClerkClient(clerk);
        var version = group.GetProperty("revision").GetInt64();
        var original = group.GetProperty("journals")[0].GetGuid();
        var expense = root + "/journals/" + group.GetProperty("journals")[1].GetGuid();
        var saved = await Read(await Post(fresh, root + "/corrections", new { reason = "Reprice opening", changes = new[] {
            new { journalId = original, expectedVersion = version, replacement = opening with { baseValue = "70" } } } }));
        AssertEntries(await Read(await fresh.GetAsync(expense + "?revision=" + version, Ct)), ["-50.00", "60.00", "-10.00"]);
        AssertEntries(await Read(await fresh.GetAsync(expense, Ct)), ["-70.00", "60.00", "10.00"]);
        var balance = await Read(await fresh.GetAsync(root + "/accounts/" + wallet, Ct));
        Assert.Equal("1000.00", balance.GetProperty("native").GetString());
        Assert.Equal("400.00", balance.GetProperty("book").GetString());
        await AuthenticationTests.AssertProblem(await Post(fresh, root + "/corrections",
            new { reason = "Change quantity", changes = new[] { new { journalId = original,
                expectedVersion = saved.GetProperty("revision").GetInt64(), replacement = opening with { amount = "101" } } } }),
            HttpStatusCode.Conflict, "replay_requires_background");
    }

    [Fact]
    public async Task Reclassification_preserves_shared_fee_accounts_and_reuses_archived_original_accounts()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var wallet = await Account(admin, root, "BANK", "wallet", "asset", "XAF");
        var shared = await Account(admin, root, "SHARED", "category", "expense");
        var other = await Account(admin, root, "OTHER", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = Start, walletId = wallet, categoryId = shared,
            amount = "10", fees = new[] { new { categoryId = shared, amount = "1", statementReference = "fee" } } };
        var group = await Read(await Post(admin, root + "/groups", new { reference = "shared", journals = new[] { expense } }),
            HttpStatusCode.Created);
        var journal = group.GetProperty("journals")[0].GetGuid();
        var route = root + "/journals/" + journal;
        object Change(long revision, Guid category) => new
        {
            reason = "Reclassify principal",
            changes = new[] { new { journalId = journal, expectedVersion = revision, replacement = expense with { categoryId = category } } }
        };
        var split = await Read(await Post(admin, root + "/corrections", Change(group.GetProperty("revision").GetInt64(), other)));
        var detail = await Read(await admin.GetAsync(route, Ct));
        var lines = detail.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal("10.00", Assert.Single(lines, x => x.GetProperty("accountId").GetGuid() == other).GetProperty("book").GetString());
        var fee = Assert.Single(lines, x => x.GetProperty("accountId").GetGuid() == shared);
        Assert.Equal("1.00", fee.GetProperty("book").GetString());
        Assert.Equal("fee", fee.GetProperty("statementReference").GetString());
        await Read(await Post(admin, root + $"/accounts/{shared}/archive", new { }));
        var combined = await Read(await Post(admin, root + "/corrections", Change(split.GetProperty("revision").GetInt64(), shared)));
        var expected = await Read(await admin.GetAsync(route, Ct));
        Assert.Equal(2, expected.GetProperty("entries").EnumerateArray().Count(x => x.GetProperty("accountId").GetGuid() == shared));
        var later = new { kind = "expense", walletId = wallet, categoryId = other, effectiveAt = Later, amount = "1" };
        for (var batch = 0; batch < 20; batch++)
        {
            using var writer = app.ClerkClient(clerk);
            await Read(await Post(writer, root + "/groups", new { reference = $"later-{batch}",
                journals = Enumerable.Repeat(later, 50).ToArray() }), HttpStatusCode.Created);
        }
        using var fresh = app.ClerkClient(clerk);
        var before = await Read(await fresh.GetAsync(root + "/accounts/" + wallet, Ct));
        await AuthenticationTests.AssertProblem(await Post(fresh, root + "/corrections",
            Change(combined.GetProperty("revision").GetInt64(), other)), HttpStatusCode.Conflict, "replay_requires_background");
        Assert.Equal(expected.GetRawText(), (await Read(await fresh.GetAsync(route, Ct))).GetRawText());
        Assert.Equal(before.GetRawText(), (await Read(await fresh.GetAsync(root + "/accounts/" + wallet, Ct))).GetRawText());
    }

    [Fact]
    public async Task Replay_limit_counts_distinct_transfers_and_linked_refunds_and_rejects_without_side_effects()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}";
        var source = await Account(admin, path, "A", "wallet", "asset", "XAF");
        var target = await Account(admin, path, "B", "wallet", "asset", "XAF");
        var income = await Account(admin, path, "IN", "category", "income");
        var sale = new { kind = "collection", walletId = source, amount = "100", effectiveAt = Start, categoryId = income };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "order", journals = new[] { sale } }), HttpStatusCode.Created);
        var original = group.GetProperty("journals")[0].GetGuid();
        var append = path + "/groups/" + group.GetProperty("id").GetGuid() + "/journals";
        var refund = await Read(await Post(admin, append, new { kind = "customerRefund", walletId = source, amount = "1",
            refundOf = original, effectiveAt = Later }), HttpStatusCode.Created);
        await Read(await Post(admin, append, new { kind = "transfer", walletId = source, destinationWalletId = target,
            amount = "1", effectiveAt = Later }), HttpStatusCode.Created);
        var deposit = sale with { walletId = target, effectiveAt = Later, amount = "1" };
        for (var remaining = 997; remaining > 0; remaining -= 50)
        {
            using var client = app.ClerkClient(clerk);
            await Read(await Post(client, path + "/groups", new { reference = $"batch-{remaining}",
                journals = Enumerable.Repeat(deposit, Math.Min(remaining, 50)).ToArray() }), HttpStatusCode.Created);
        }
        using var fresh = app.ClerkClient(clerk);
        var change = new { journalId = original, expectedVersion = group.GetProperty("revision").GetInt64(),
            replacement = sale with { amount = "101" } };
        var accepted = await Read(await Post(fresh, path + "/corrections", new { reason = "at limit", changes = new[] { change } }));
        await using (var snapshot = database.CreateContext())
        {
            var revision = accepted.GetProperty("revision").GetInt64();
            Assert.Equal(1, await snapshot.JournalValuations.CountAsync(x => x.OrganisationId == org && x.Revision == revision, Ct));
            var corrected = await Read(await fresh.GetAsync(path + "/journals/" + original, Ct));
            Assert.Equal(revision, corrected.GetProperty("revision").GetInt64());
            Assert.Equal("99.00", (await Read(await fresh.GetAsync(path + "/accounts/" + source, Ct))).GetProperty("native").GetString());
        }
        await AuthenticationTests.AssertProblem(await Post(fresh, path + "/groups?replay=true",
            new { reference = "too-early", journals = new[] { sale } }), HttpStatusCode.Conflict, "replay_requires_background");
        await Read(await Post(fresh, append, deposit), HttpStatusCode.Created);
        await using var db = database.CreateContext();
        async Task<int[]> Counts() => [
            await db.JournalVersions.CountAsync(x => x.OrganisationId == org, Ct),
            await db.JournalValuations.CountAsync(x => x.OrganisationId == org, Ct),
            await db.LedgerRevisions.CountAsync(x => x.OrganisationId == org, Ct),
            await db.LedgerReceipts.CountAsync(x => x.OrganisationId == org, Ct),
            await db.AuditEvents.CountAsync(x => x.OrganisationId == org, Ct)
        ];
        var counts = await Counts();
        var balances = await Read(await fresh.GetAsync(path + "/accounts", Ct));
        var next = change with { expectedVersion = accepted.GetProperty("revision").GetInt64(), replacement = sale with { amount = "102" } };
        await AuthenticationTests.AssertProblem(await Post(fresh, path + "/corrections",
            new { reason = "over limit", changes = new[] { next } }), HttpStatusCode.Conflict, "replay_requires_background");
        Assert.Equal(counts, await Counts());
        Assert.Equal(balances.GetRawText(), (await Read(await fresh.GetAsync(path + "/accounts", Ct))).GetRawText());
        var otherIncome = await Account(fresh, path, "IN2", "category", "income");
        var classification = next with { replacement = sale with { amount = "101", categoryId = otherIncome } };
        await AuthenticationTests.AssertProblem(await Post(fresh, path + "/corrections",
            new { reason = "incomplete reclassification", changes = new[] { classification } }), HttpStatusCode.Conflict, "linked_refunds");
        var refundId = refund.GetProperty("journals")[0].GetGuid();
        var reclassified = await Read(await Post(fresh, path + "/corrections", new
        {
            reason = "correct income category",
            changes = new object[] { classification, new
            {
                journalId = refundId, expectedVersion = refund.GetProperty("revision").GetInt64(),
                replacement = new { kind = "customerRefund", walletId = source, amount = "1", refundOf = original, effectiveAt = Later }
            } }
        }));
        foreach (var journal in new[] { original, refundId })
        {
            var url = path + "/journals/" + journal;
            var corrected = await Read(await fresh.GetAsync(url, Ct));
            Assert.Equal(otherIncome, corrected.GetProperty("facts").GetProperty("categoryId").GetGuid());
            Assert.Contains(corrected.GetProperty("entries").EnumerateArray(), x => x.GetProperty("accountId").GetGuid() == otherIncome);
            var prior = await Read(await fresh.GetAsync(url + "?revision=" + accepted.GetProperty("revision"), Ct));
            Assert.Equal(income, prior.GetProperty("facts").GetProperty("categoryId").GetGuid());
        }
        var correctedRevision = reclassified.GetProperty("revision").GetInt64();
        Assert.Equal(2, await db.JournalValuations.CountAsync(x => x.OrganisationId == org && x.Revision == correctedRevision, Ct));
        Assert.Equal("99.00", (await Read(await fresh.GetAsync(path + "/accounts/" + source, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Historical_replacement_reprices_downstream_transfers_and_void_preserves_the_original()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var source = await Account(admin, path, "A", "wallet", "asset", "NGN");
        var target = await Account(admin, path, "B", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var opening = new { kind = "openingFunds", walletId = source, effectiveAt = Start, amount = "100", baseValue = "50" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "replay",
            journals = new object[]
            {
                opening,
                new { kind = "transfer", walletId = source, destinationWalletId = target, effectiveAt = Later, amount = "60" },
                new { kind = "expense", walletId = target, categoryId = cost, effectiveAt = Later, amount = "20", rate = "0.6" }
            }
        }), HttpStatusCode.Created);
        var ids = group.GetProperty("journals").EnumerateArray().Select(x => x.GetGuid()).ToArray();
        var old = group.GetProperty("revision").GetInt64();
        var change = new { reason = "Correct acquisition value", changes = new[] {
            new { journalId = ids[0], expectedVersion = old, replacement = opening with { baseValue = "70" } } } };
        var route = path + "/corrections";
        var key = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(member, route, change)).StatusCode);
        var saved = await Read(await Post(admin, route, change, key));
        Assert.Equal(old + 1, saved.GetProperty("revision").GetInt64());
        Assert.Equal(saved.GetRawText(), (await Read(await Post(admin, route, change, key))).GetRawText());
        await AuthenticationTests.AssertProblem(await Post(admin, route, change), HttpStatusCode.Conflict, "stale_version");
        var expense = path + "/journals/" + ids[2];
        AssertEntries(await Read(await admin.GetAsync(expense + "?revision=" + old, Ct)), ["-10.00", "12.00", "-2.00"]);
        AssertEntries(await Read(await admin.GetAsync(expense, Ct)), ["-14.00", "12.00", "2.00"]);
        await using var db = database.CreateContext();
        var fx = await db.LedgerAccounts.Where(x => x.OrganisationId == id && (x.Role == "realisedFxGain" || x.Role == "realisedFxLoss"))
            .Select(x => x.Id).ToArrayAsync(Ct);
        var publication = await db.LedgerRevisions.SingleAsync(x => x.OrganisationId == id && x.Number == old + 1, Ct);
        Assert.All(fx, account => Assert.Contains(account, publication.ChangedIds));
        Assert.Equal("28.00", (await Read(await admin.GetAsync(path + "/accounts/" + source, Ct))).GetProperty("book").GetString());
        Assert.Equal("28.00", (await Read(await admin.GetAsync(path + "/accounts/" + target, Ct))).GetProperty("book").GetString());
        var cancel = new { reason = "Expense cancelled", changes = new[] {
            new { journalId = ids[2], expectedVersion = old, @void = true } } };
        await Read(await Post(admin, route, cancel));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(expense, Ct)).StatusCode);
        AssertEntries(await Read(await admin.GetAsync(expense + "?revision=" + (old + 1), Ct)), ["-14.00", "12.00", "2.00"]);
        Assert.Equal("42.00", (await Read(await admin.GetAsync(path + "/accounts/" + target, Ct))).GetProperty("book").GetString());
    }

    [Fact]
    public async Task Corrections_validate_retained_and_replaced_refunds_as_one_batch()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "CASH", "wallet", "asset", "XAF");
        var sales = await Account(admin, path, "SALES", "category", "income");
        var sale = new { kind = "collection", effectiveAt = Start, walletId = wallet, amount = "100", categoryId = sales };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "sale", journals = new[] { sale } }), HttpStatusCode.Created);
        var original = group.GetProperty("journals")[0].GetGuid();
        var refund = new { kind = "customerRefund", effectiveAt = Later, walletId = wallet, amount = "70", refundOf = original };
        var appended = await Read(await Post(admin, path + "/groups/" + group.GetProperty("id").GetGuid() + "/journals", refund),
            HttpStatusCode.Created);
        var update = new { journalId = original, expectedVersion = group.GetProperty("revision").GetInt64(), replacement = sale with { amount = "90" } };
        var route = path + "/corrections";
        var reduced = await Read(await Post(admin, route, new { reason = "reduce sale", changes = new[] { update } }));
        var lower = update with { expectedVersion = reduced.GetProperty("revision").GetInt64(), replacement = sale with { amount = "50" } };
        await AuthenticationTests.AssertProblem(await Post(admin, route, new { reason = "too low", changes = new[] { lower } }),
            HttpStatusCode.Conflict, "linked_refunds");
        var adjustRefund = new { journalId = appended.GetProperty("journals")[0].GetGuid(),
            expectedVersion = appended.GetProperty("revision").GetInt64(), replacement = refund with { amount = "40" } };
        var revised = await Account(admin, path, "REVISED", "category", "income");
        var reclassified = lower with { replacement = lower.replacement with { categoryId = revised } };
        await Read(await Post(admin, route, new { reason = "adjust together", changes = new object[] { adjustRefund, reclassified } }));
        var corrected = await Read(await admin.GetAsync(path + "/journals/" + adjustRefund.journalId, Ct));
        Assert.Equal(revised, corrected.GetProperty("facts").GetProperty("categoryId").GetGuid());
        Assert.Equal(revised, corrected.GetProperty("entries")[1].GetProperty("accountId").GetGuid());
        Assert.Equal("10.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Voided_scheduled_expense_no_longer_blocks_a_rate_change()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "FX", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        async Task Confirm(string rate)
        {
            var preview = await Read(await Post(admin, path + "/rates/preview", new { currency = "NGN", effectiveFrom = Start, rate }));
            await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        }
        await Confirm("0.5");
        var group = await Read(await Post(admin, path + "/groups", new { reference = "charge",
            journals = new[] { new { kind = "expense", effectiveAt = Later, walletId = wallet, categoryId = cost, amount = "20" } } }),
            HttpStatusCode.Created);
        await Read(await Post(admin, path + "/corrections", new { reason = "cancel charge", changes = new[] {
            new { journalId = group.GetProperty("journals")[0].GetGuid(), expectedVersion = group.GetProperty("revision").GetInt64(), @void = true } } }));
        await Confirm("0.6");
    }

    [Fact]
    public async Task Overview_rounds_each_wallet_before_aggregating_across_batches()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var preview = await Read(await Post(admin, root + "/rates/preview", new { currency = "NGN", effectiveFrom = Start, rate = "0.5" }));
        await Read(await Post(admin, root + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        await using var db = database.CreateContext();
        for (var i = 0; i < 513; i++)
        {
            var wallet = new LedgerAccount
            {
                OrganisationId = org, Code = $"W{i}", Name = $"Wallet {i}", Currency = "NGN",
                Classification = "asset", Kind = "wallet"
            };
            wallet.SetPosition(new WalletPosition(0.01m, 0.01m));
            db.LedgerAccounts.Add(wallet);
        }
        await db.SaveChangesAsync(Ct);
        var result = await Read(await admin.GetAsync(root + "/reports/wallet-overview", Ct));
        var currency = Assert.Single(result.GetProperty("currencies").EnumerateArray());
        Assert.Equal(513, currency.GetProperty("wallets").GetInt32());
        Assert.Equal("5.13", currency.GetProperty("native").GetString());
        Assert.Equal("0.00", result.GetProperty("marketValue").GetString());
        Assert.Equal("-5.13", result.GetProperty("unrealisedFx").GetString());
    }

    [Fact]
    public async Task Reporting_quote_values_the_wallet_without_changing_its_book_or_posting_fx()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "valuation",
            journals = new object[]
            {
                new { kind = "openingFunds", walletId = wallet, effectiveAt = Start, amount = "656", baseValue = "328" },
                new { kind = "expense", walletId = wallet, categoryId = cost, effectiveAt = Later, amount = "200", rate = "0.5" }
            }
        }), HttpStatusCode.Created);
        var route = path + $"/accounts/{wallet}/valuation?at={Later}";
        var overview = path + "/reports/wallet-overview";
        var incomplete = await Read(await member.GetAsync(overview, Ct));
        Assert.Equal("228.00", incomplete.GetProperty("book").GetString());
        Assert.Equal(JsonValueKind.Null, incomplete.GetProperty("marketValue").ValueKind);
        Assert.Equal("NGN", Assert.Single(incomplete.GetProperty("currencies").EnumerateArray()).GetProperty("currency").GetString());
        await AuthenticationTests.AssertProblem(await member.GetAsync(route, Ct), HttpStatusCode.Conflict, "missing_rate");
        var preview = await Read(await Post(admin, path + "/rates/preview", new { currency = "NGN", effectiveFrom = Later, rate = "0.6" }));
        var quote = await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        var account = path + "/accounts/" + wallet;
        var before = await Read(await admin.GetAsync(account, Ct));
        var result = await Read(await member.GetAsync(route, Ct));
        Assert.Equal("456.00", result.GetProperty("native").GetString());
        Assert.Equal("228.00", result.GetProperty("book").GetString());
        Assert.Equal("273.60", result.GetProperty("marketValue").GetString());
        Assert.Equal("45.60", result.GetProperty("unrealisedFx").GetString());
        var current = await Read(await member.GetAsync(overview, Ct));
        Assert.Equal("273.60", current.GetProperty("marketValue").GetString());
        Assert.Equal("45.60", current.GetProperty("unrealisedFx").GetString());
        Assert.Equal("456.00", current.GetProperty("currencies")[0].GetProperty("native").GetString());
        using var outsider = app.ClerkClient($"org_{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(overview, Ct)).StatusCode);
        Assert.Equal(quote.GetProperty("id").GetGuid(), result.GetProperty("ratePointId").GetGuid());
        Assert.Equal(before.GetRawText(), (await Read(await admin.GetAsync(account, Ct))).GetRawText());
        await AuthenticationTests.AssertProblem(await member.GetAsync(route + "&revision=" + group.GetProperty("revision").GetInt64(), Ct),
            HttpStatusCode.Conflict, "missing_rate");
        await AuthenticationTests.AssertProblem(await member.GetAsync(path + $"/accounts/{cost}/valuation?at={Later}", Ct),
            HttpStatusCode.BadRequest, "validation_failed");
        await using var db = database.CreateContext();
        Assert.Equal(2, await db.Journals.CountAsync(x => x.OrganisationId == id, Ct));
        var pinned = route + "&revision=" + result.GetProperty("revision").GetInt64();
        await Read(await Post(admin, path + "/groups", new
        {
            reference = "same-time",
            journals = new[] { new { kind = "expense", walletId = wallet, categoryId = cost, effectiveAt = Later, amount = "6" } }
        }), HttpStatusCode.Created);
        var latest = await Read(await member.GetAsync(route, Ct));
        Assert.Equal("450.00", latest.GetProperty("native").GetString());
        Assert.Equal("225.00", latest.GetProperty("book").GetString());
        Assert.Equal("270.00", latest.GetProperty("marketValue").GetString());
        var historical = await Read(await member.GetAsync(pinned, Ct));
        Assert.Equal(result.GetRawText(), historical.GetRawText());
    }

    [Fact]
    public async Task Debt_valuation_excludes_later_entries_and_preserves_the_signed_difference()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "DEBT", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var preview = await Read(await Post(admin, path + "/rates/preview", new { currency = "NGN", effectiveFrom = Start, rate = "0.7" }));
        await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        await Read(await Post(admin, path + "/groups", new
        {
            reference = "debt",
            journals = new object[]
            {
                new { kind = "openingDebt", walletId = wallet, effectiveAt = Start, amount = "50", baseValue = "30" },
                new { kind = "expense", walletId = wallet, categoryId = cost, effectiveAt = Later, amount = "10" }
            }
        }), HttpStatusCode.Created);
        var result = await Read(await admin.GetAsync(path + $"/accounts/{wallet}/valuation?at={Start}", Ct));
        Assert.Equal("-50.00", result.GetProperty("native").GetString());
        Assert.Equal("-35.00", result.GetProperty("marketValue").GetString());
        Assert.Equal("-5.00", result.GetProperty("unrealisedFx").GetString());
    }

    [Fact]
    public async Task Checkpoint_selection_skips_a_restated_prefix_and_retains_the_previous_revision()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var opening = new { kind = "openingFunds", walletId = wallet, effectiveAt = Start, amount = "100" };
        var posted = await Read(await Post(admin, path + "/groups", new { reference = "open", journals = new[] { opening } }),
            HttpStatusCode.Created);
        var expense = new { kind = "expense", walletId = wallet, effectiveAt = Later, amount = "10", categoryId = cost };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "fees", journals = new[] { expense, expense } }),
            HttpStatusCode.Created);
        var old = group.GetProperty("revision").GetInt64();
        await using var db = database.CreateContext();
        Assert.Equal(2, await db.WalletCheckpoints.CountAsync(x => x.OrganisationId == org, Ct));
        var range = path + $"/accounts/{wallet}/statement?from={Later}&until=2026-10-03T00:00:00Z";
        var prior = await Read(await admin.GetAsync(range, Ct));
        Assert.Equal("100.00", prior.GetProperty("openingBook").GetString());
        Assert.Equal("80.00", prior.GetProperty("closingBook").GetString());
        await Read(await Post(admin, path + "/corrections", new { reason = "Correct opening", changes = new[] {
            new { journalId = posted.GetProperty("journals")[0].GetGuid(), expectedVersion = posted.GetProperty("revision").GetInt64(),
                replacement = opening with { amount = "150" } } } }));
        var corrected = await Read(await admin.GetAsync(range, Ct));
        Assert.Equal("150.00", corrected.GetProperty("openingBook").GetString());
        Assert.Equal("140.00", corrected.GetProperty("items")[0].GetProperty("runningNative").GetString());
        Assert.Equal("130.00", corrected.GetProperty("closingBook").GetString());
        Assert.Equal(prior.GetRawText(), (await Read(await admin.GetAsync(range + "&revision=" + old, Ct))).GetRawText());
        var valuation = path + $"/accounts/{wallet}/valuation?at=";
        Assert.Equal("150.00", (await Read(await admin.GetAsync(valuation + Start, Ct))).GetProperty("native").GetString());
        Assert.Equal("130.00", (await Read(await admin.GetAsync(valuation + Later, Ct))).GetProperty("native").GetString());
        await db.WalletCheckpoints.Where(x => x.OrganisationId == org).ExecuteDeleteAsync(Ct);
        Assert.Equal(corrected.GetRawText(), (await Read(await admin.GetAsync(range, Ct))).GetRawText());
    }

    [Fact]
    public async Task Statement_pins_running_balances_across_pages_and_a_new_posting()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "NGN");
        var expense = await Account(admin, path, "COST", "category", "expense");
        var spend = new { kind = "expense", walletId = wallet, categoryId = expense, effectiveAt = Later, amount = "150", rate = "0.6" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "order", journals = new object[]
            {
                new { kind = "openingFunds", walletId = wallet, effectiveAt = Start, amount = "100", baseValue = "50" },
                spend, spend with { amount = "10" }
            }
        }), HttpStatusCode.Created);
        var route = path + $"/accounts/{wallet}/statement?from={Later}&until=2026-10-03T00:00:00Z";
        var first = await Read(await member.GetAsync(route + "&limit=1", Ct));
        Assert.Equal("100.00", first.GetProperty("openingNative").GetString());
        Assert.Equal("50.00", first.GetProperty("openingBook").GetString());
        Assert.Equal("0.00", first.GetProperty("items")[0].GetProperty("runningNative").GetString());
        var cursor = first.GetProperty("next").GetString();
        var revision = group.GetProperty("revision").GetInt64();
        await Read(await Post(admin, path + "/groups", new { reference = "late", journals = new[] { spend with { amount = "5" } } }),
            HttpStatusCode.Created);
        using var key = ApiKeyTests.KeyClient(app, (await ApiKeyTests.Create(admin, id)).Token);
        var second = await Read(await key.GetAsync(route + $"&after={cursor}&revision={revision}", Ct));
        Assert.Equal(2, second.GetProperty("items").GetArrayLength());
        Assert.Equal("-30.00", second.GetProperty("items")[0].GetProperty("runningBook").GetString());
        Assert.Equal("-60.00", second.GetProperty("items")[1].GetProperty("runningNative").GetString());
        Assert.Equal("-36.00", second.GetProperty("closingBook").GetString());
        Assert.Equal("-65.00", (await Read(await member.GetAsync(route, Ct))).GetProperty("closingNative").GetString());
        var empty = await Read(await member.GetAsync(path + $"/accounts/{wallet}/statement?from=2026-10-01T01:00:00Z&until={Later}", Ct));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal("50.00", empty.GetProperty("closingBook").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync(route + $"&after={cursor}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync(route + $"&after=invalid&revision={revision}", Ct)).StatusCode);
        using var outsider = app.ClerkClient($"org_{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(route, Ct)).StatusCode);
    }

    [Fact]
    public async Task Refunds_bound_principal_and_actual_fee_recoveries_separately_after_category_archive()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "CASH", "wallet", "asset", "XAF");
        var sales = await Account(admin, path, "SALES", "category", "income");
        var fee = await Account(admin, path, "FEE", "category", "expense");
        var order = await Read(await Post(admin, path + "/groups", new
        {
            reference = "sale", journals = new[] { new { kind = "collection", effectiveAt = Start, walletId = wallet,
                categoryId = sales, amount = "100", fees = new[] { new { categoryId = fee, amount = "4" } } } }
        }), HttpStatusCode.Created);
        var original = order.GetProperty("journals")[0].GetGuid();
        var route = path + "/groups/" + order.GetProperty("id").GetGuid() + "/journals";
        var foreign = await Account(admin, path, "FOREIGN", "wallet", "asset", "NGN");
        var before = await Read(await admin.GetAsync(path + "/accounts/" + foreign, Ct));
        var invalid = await Read(await Post(admin, route, new
        {
            kind = "customerRefund", effectiveAt = Later, walletId = foreign, amount = "60", refundOf = original, rate = "0.5"
        }), HttpStatusCode.BadRequest);
        Assert.True(invalid.GetProperty("errors").TryGetProperty("walletId", out _));
        var after = await Read(await admin.GetAsync(path + "/accounts/" + foreign, Ct));
        Assert.Equal(before.GetProperty("revision").GetInt64(), after.GetProperty("revision").GetInt64());
        Assert.Equal("0.00", after.GetProperty("native").GetString());
        Assert.Equal("0.00", after.GetProperty("book").GetString());
        foreach (var category in new[] { sales, fee })
            await Read(await Post(admin, path + $"/accounts/{category}/archive", new { }));
        var refund = new { kind = "customerRefund", effectiveAt = Later, walletId = wallet, amount = "60", refundOf = original };
        var first = await Read(await Post(admin, route, refund), HttpStatusCode.Created);
        var detail = await Read(await admin.GetAsync(path + "/journals/" + first.GetProperty("journals")[0].GetGuid(), Ct));
        AssertEntries(detail, ["-60.00", "60.00"]);
        Assert.Equal(sales, detail.GetProperty("entries")[1].GetProperty("accountId").GetGuid());
        Assert.Equal(original, detail.GetProperty("facts").GetProperty("refundOf").GetGuid());
        await AuthenticationTests.AssertProblem(await Post(admin, route, refund), HttpStatusCode.Conflict, "refund_exceeds_original");
        var recovery = new { kind = "feeRecovery", effectiveAt = Later, walletId = wallet, amount = "4", refundOf = original, feeIndex = 0 };
        await Read(await Post(admin, route, recovery), HttpStatusCode.Created);
        await AuthenticationTests.AssertProblem(await Post(admin, route, recovery), HttpStatusCode.Conflict, "refund_exceeds_original");
        await Read(await Post(admin, route, refund with { amount = "40" }), HttpStatusCode.Created);
        Assert.Equal("0.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Concurrent_provider_refunds_cannot_exceed_the_original_expense()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "CASH", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var order = await Read(await Post(admin, path + "/groups", new
        {
            reference = "purchase", journals = new[] { new { kind = "expense", effectiveAt = Start, walletId = wallet,
                categoryId = cost, amount = "100" } }
        }), HttpStatusCode.Created);
        var route = path + "/groups/" + order.GetProperty("id").GetGuid() + "/journals";
        var refund = new { kind = "providerRefund", effectiveAt = Later, walletId = wallet, amount = "60",
            refundOf = order.GetProperty("journals")[0].GetGuid() };
        var responses = await Task.WhenAll(Post(admin, route, refund), Post(admin, route, refund));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("-40.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Group_search_switches_accounts_only_when_a_new_valuation_of_the_same_version_is_published()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}";
        var wallet = await Account(admin, path, "BANK", "wallet", "asset", "XAF");
        var before = await Account(admin, path, "BEFORE", "category", "expense");
        var after = await Account(admin, path, "AFTER", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = Start, walletId = wallet, categoryId = before, amount = "10" };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "order", journals = new[] { expense } }),
            HttpStatusCode.Created);
        var pin = group.GetProperty("revision").GetInt64();
        var journal = group.GetProperty("journals")[0].GetGuid();
        await using var db = database.CreateContext();
        var version = await db.JournalVersions.SingleAsync(x => x.OrganisationId == org && x.JournalId == journal, Ct);
        var batch = new ValuationBatch { OrganisationId = org, SourceRevision = pin };
        var staged = new JournalValuation { OrganisationId = org, VersionId = version.Id, BatchId = batch.Id, Revision = null };
        db.AddRange(batch, staged);
        foreach (var (account, amount, ordinal) in new[] { (wallet, -10m, 1), (after, 10m, 2) })
            db.JournalEntries.Add(new JournalEntry { OrganisationId = org, ValuationId = staged.Id, AccountId = account,
                Currency = "XAF", Ordinal = ordinal, Native = amount, Book = amount, Economic = amount });
        await db.SaveChangesAsync(Ct);
        async Task<int> Matches(Guid account, long revision) =>
            (await Read(await admin.GetAsync($"{path}/groups?search={account}&revision={revision}", Ct)))
                .GetProperty("items").GetArrayLength();
        Assert.Equal(1, await Matches(before, pin));
        Assert.Equal(0, await Matches(after, pin));
        db.LedgerRevisions.Add(new LedgerRevision { OrganisationId = org, Number = pin + 1, Operation = "journals.replayed",
            RecordedAt = app.Clock.GetUtcNow(), ActorId = "test", ChangedIds = [journal] });
        batch.PublishedRevision = pin + 1;
        await db.SaveChangesAsync(Ct);
        Assert.Equal(0, await Matches(before, pin + 1));
        Assert.Equal(1, await Matches(after, pin + 1));
        Assert.Equal(1, await Matches(before, pin));
        Assert.Equal(0, await Matches(after, pin));
    }

    [Fact]
    public async Task Group_search_matches_literal_text_and_only_current_published_lines_at_the_pin()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "FULFILMENT", "category", "expense");
        var other = await Account(admin, path, "OTHER", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = Start, walletId = wallet, categoryId = cost,
            amount = "10", statementReference = "bank-437", notes = "Dispatch confirmed" };
        var groups = path + "/groups";
        var group = await Read(await Post(admin, groups, new
        {
            reference = "receipt-12", description = "5% discount", journals = new[] { expense }
        }), HttpStatusCode.Created);
        var revision = group.GetProperty("revision").GetInt64();
        var journalId = group.GetProperty("journals")[0].GetGuid();
        var id = group.GetProperty("id").GetGuid();
        await Read(await Post(admin, groups, new { reference = "second", journals = new[] {
            expense with { categoryId = other, statementReference = "bank-900", notes = "Pending" } } }), HttpStatusCode.Created);
        async Task<Guid[]> Search(string term, string extra = "")
        {
            var page = await Read(await admin.GetAsync($"{groups}?order=newest&search={Uri.EscapeDataString(term)}{extra}", Ct));
            return page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        }
        foreach (var term in new[] { "ceipt", "%", "discount", "FULFIL", cost.ToString(), "437", "confirmed" })
            Assert.Equal(id, Assert.Single(await Search(term)));
        Assert.Empty(await Search("_"));
        var change = new { journalId, expectedVersion = revision,
            replacement = expense with { categoryId = other, statementReference = "replacement", notes = "Delivered" } };
        await Read(await Post(admin, path + "/corrections", new { reason = "correct expense", changes = new[] { change } }));
        var journal = $"{path}/journals/{journalId}";
        Assert.Equal("Delivered", (await Read(await admin.GetAsync(journal, Ct))).GetProperty("facts").GetProperty("notes").GetString());
        Assert.Equal("Dispatch confirmed", (await Read(await admin.GetAsync($"{journal}?revision={revision}", Ct)))
            .GetProperty("facts").GetProperty("notes").GetString());
        Assert.Empty(await Search("confirmed"));
        Assert.Equal(id, Assert.Single(await Search("confirmed", $"&revision={revision}")));
        Assert.Empty(await Search("437"));
        Assert.Empty(await Search("FULFIL"));
        Assert.Equal(id, Assert.Single(await Search("437", $"&revision={revision}")));
        Assert.Empty(await Search("replacement", $"&revision={revision}"));
        await AuthenticationTests.AssertProblem(await admin.GetAsync($"{groups}?search=second&after={id}&revision={revision}", Ct),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Group_date_order_pins_the_first_journal_and_pages_through_ties()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = Start, walletId = wallet, categoryId = cost, amount = "10" };
        var groups = path + "/groups";
        async Task<Guid> Create(string reference, string instant) =>
            (await Read(await Post(admin, groups, new { reference, journals = new[] { expense with { effectiveAt = instant } } }),
                HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var original = await Create("original", Start);
        var a = await Create("a", Later);
        var b = await Create("b", Later);
        await Read(await Post(admin, $"{groups}/{original}/journals", expense with { effectiveAt = "2026-10-03T00:00:00Z" }),
            HttpStatusCode.Created);
        var first = await Read(await admin.GetAsync(groups + "?order=newest&limit=1", Ct));
        var cursor = first.GetProperty("next").GetGuid();
        var tied = new[] { a, b }.Order().ToArray();
        Assert.Equal(tied[0], cursor);
        var revision = first.GetProperty("revision").GetInt64();
        await Create("later", "2026-10-04T00:00:00Z");
        var rest = await Read(await admin.GetAsync($"{groups}?order=newest&revision={revision}&after={cursor}", Ct));
        Assert.Equal(new[] { tied[1], original },
            rest.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        var oldest = $"{groups}?order=oldest&revision={revision}&limit=1";
        var page = await Read(await admin.GetAsync(oldest, Ct));
        foreach (var expected in new[] { original, tied[0] })
        {
            Assert.Equal(expected, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
            Assert.Equal(expected, page.GetProperty("next").GetGuid());
            page = await Read(await admin.GetAsync($"{oldest}&after={expected}", Ct));
        }
        Assert.Equal(tied[1], Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
        var detail = await Read(await admin.GetAsync($"{groups}/{original}", Ct));
        var journalId = detail.GetProperty("journals")[0].GetGuid();
        var journal = await Read(await admin.GetAsync($"{path}/journals/{journalId}", Ct));
        var change = new { journalId, expectedVersion = journal.GetProperty("version").GetInt64(),
            replacement = expense with { effectiveAt = "2026-10-05T00:00:00Z" } };
        await Read(await Post(admin, path + "/corrections", new { reason = "correct date", changes = new[] { change } }));
        var refreshed = await Read(await admin.GetAsync(groups + "?order=newest", Ct));
        Assert.Equal(original, refreshed.GetProperty("items")[0].GetProperty("id").GetGuid());
        var pinned = await Read(await admin.GetAsync($"{groups}?order=oldest&revision={revision}", Ct));
        Assert.Equal(DateTimeOffset.Parse(Start), pinned.GetProperty("items")[0].GetProperty("effectiveAt").GetDateTimeOffset());
        await AuthenticationTests.AssertProblem(await admin.GetAsync(groups + "?order=unknown", Ct),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Appended_event_has_a_new_publication_revision_but_keeps_group_identity()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var first = new { kind = "expense", effectiveAt = Start, walletId = wallet, categoryId = cost, amount = "10" };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "order", source = "provider", journals = new[] { first } }), HttpStatusCode.Created);
        var route = path + "/groups/" + group.GetProperty("id").GetGuid();
        var second = new { first.kind, effectiveAt = Later, first.walletId, first.categoryId, amount = "2", externalId = "extra" };
        var future = await Read(await Post(admin, route + "/journals", second with { effectiveAt = "9999-01-01T00:00:00Z" }),
            HttpStatusCode.BadRequest);
        Assert.True(future.GetProperty("errors").TryGetProperty("effectiveAt", out _));
        var badFee = await Read(await Post(admin, route + "/journals", new
        {
            first.kind, first.effectiveAt, first.walletId, first.categoryId, first.amount,
            fees = new[] { new { categoryId = wallet, amount = "1" } }
        }), HttpStatusCode.BadRequest);
        Assert.True(badFee.GetProperty("errors").TryGetProperty("fees[0].categoryId", out _));
        var key = Guid.NewGuid();
        var appended = await Read(await Post(admin, route + "/journals", second, key), HttpStatusCode.Created);
        Assert.Equal(appended.GetRawText(), (await Read(await Post(admin, route + "/journals", second, key), HttpStatusCode.Created)).GetRawText());
        var prior = group.GetProperty("revision").GetInt64();
        Assert.Equal(prior + 1, appended.GetProperty("revision").GetInt64());
        var pinned = await Read(await admin.GetAsync(route + "?revision=" + prior, Ct));
        Assert.Equal(group.GetProperty("journals").GetRawText(), pinned.GetProperty("journals").GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(route + "?revision=" + (prior - 1), Ct)).StatusCode);
        await AuthenticationTests.AssertProblem(await admin.GetAsync(route + "?revision=" + (prior + 2), Ct),
            HttpStatusCode.BadRequest, "validation_failed");
        var journal = path + "/journals/" + appended.GetProperty("journals")[0].GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(journal + "?revision=" + prior, Ct)).StatusCode);
        Assert.Equal("provider", (await Read(await admin.GetAsync(journal, Ct))).GetProperty("source").GetString());
        Assert.Equal(2, (await Read(await admin.GetAsync(route, Ct))).GetProperty("journals").GetArrayLength());
        await AuthenticationTests.AssertProblem(await Post(admin, route + "/journals", second), HttpStatusCode.Conflict, "external_id_exists");
    }

    [Fact]
    public async Task Exchange_clears_debt_and_preserves_actual_quantities()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var source = await Account(admin, path, "SOURCE", "wallet", "asset", "XAF");
        var destination = await Account(admin, path, "DEST", "wallet", "asset", "NGN");
        var exchange = new { kind = "exchange", effectiveAt = Later, walletId = source,
            destinationWalletId = destination, amount = "56", destinationAmount = "80", baseValue = (string?)null };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "settlement", journals = new object[]
            {
                new { kind = "openingDebt", effectiveAt = Start, walletId = destination, amount = "50", baseValue = "30" },
                exchange
            }
        }), HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[1].GetGuid(), Ct));
        AssertEntries(journal, ["-56.00", "30.00", "21.00", "5.00"]);
        Assert.Equal("NGN", journal.GetProperty("entries")[1].GetProperty("currency").GetString());
        Assert.Equal("80.00", journal.GetProperty("facts").GetProperty("destinationAmount").GetString());
        var foreign = await Account(admin, path, "OTHER", "wallet", "asset", "EUR");
        var cross = exchange with { walletId = destination, destinationWalletId = foreign, amount = "30", destinationAmount = "1" };
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups", new { reference = "unpriced", journals = new[] { cross } }),
            HttpStatusCode.BadRequest, "validation_failed");
        var priced = await Read(await Post(admin, path + "/groups", new
        {
            reference = "priced", journals = new[] { cross with { baseValue = "24" } }
        }), HttpStatusCode.Created);
        AssertEntries(await Read(await admin.GetAsync(path + "/journals/" + priced.GetProperty("journals")[0].GetGuid(), Ct)),
            ["-21.00", "24.00", "-3.00"]);
    }

    [Fact]
    public async Task Exchange_prices_fees_from_the_actual_base_leg_without_rounding_the_rate()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var sold = await Account(admin, path, "SOLD", "wallet", "asset", "NGN");
        var received = await Account(admin, path, "RECEIVED", "wallet", "asset", "XAF");
        var fee = await Account(admin, path, "FEE", "category", "expense");
        var deal = new { kind = "exchange", effectiveAt = Start, walletId = sold, destinationWalletId = received,
            amount = "3", destinationAmount = "1", baseValue = (string?)null,
            fees = new[] { new { categoryId = fee, amount = "4", statementReference = "charge" } } };
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "wrong", journals = new[] { deal with { baseValue = "1.01" } } }),
            HttpStatusCode.BadRequest, "validation_failed");
        var group = await Read(await Post(admin, path + "/groups", new { reference = "deal", journals = new[] { deal } }),
            HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[0].GetGuid(), Ct));
        AssertEntries(journal, ["-1.00", "1.00", "-1.33", "1.33"]);
        Assert.Equal("charge", journal.GetProperty("entries")[2].GetProperty("statementReference").GetString());
    }

    [Fact]
    public async Task Explicit_source_quote_prices_the_fee_independently_of_rounded_principal()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var sold = await Account(admin, path, "SOLD", "wallet", "asset", "NGN");
        var received = await Account(admin, path, "RECEIVED", "wallet", "asset", "EUR");
        var fee = await Account(admin, path, "FEE", "category", "expense");
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "quoted", journals = new[] { new { kind = "exchange", effectiveAt = Start, walletId = sold,
                destinationWalletId = received, amount = "0.03", destinationAmount = "0.01", rate = "0.5",
                fees = new[] { new { categoryId = fee, amount = "1" } } } }
        }), HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[0].GetGuid(), Ct));
        AssertEntries(journal, ["-0.02", "0.02", "-0.50", "0.50"]);
    }

    [Fact]
    public async Task Capital_funding_credits_equity_without_income_and_cannot_be_repaid_as_a_loan()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "BANK", "wallet", "asset", "XAF");
        var capital = await Account(admin, path, "CAPITAL", "category", "equity");
        var funding = new { kind = "funding", effectiveAt = Start, walletId = wallet, categoryId = capital, amount = "100" };
        var group = await Read(await Post(admin, path + "/groups", new { reference = "capital", journals = new[] { funding } }),
            HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[0].GetGuid(), Ct));
        AssertEntries(journal, ["100.00", "-100.00"]);
        Assert.Equal(wallet, journal.GetProperty("entries")[0].GetProperty("accountId").GetGuid());
        Assert.Equal(capital, journal.GetProperty("entries")[1].GetProperty("accountId").GetGuid());
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "wrong", journals = new[] { funding with { kind = "repayment", effectiveAt = Later } } }),
            HttpStatusCode.BadRequest, "validation_failed");
        Assert.Equal("100.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
    }

    [Fact]
    public async Task Loan_funding_and_repayment_keep_principal_out_of_profit()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "CASH", "wallet", "asset", "XAF");
        var loan = await Account(admin, path, "LOAN", "category", "liability");
        var interest = await Account(admin, path, "INTEREST", "category", "expense");
        var funding = new { kind = "funding", effectiveAt = Start, walletId = wallet, categoryId = loan, amount = "100" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "loan", journals = new object[] { funding,
                new { kind = "repayment", effectiveAt = Later, walletId = wallet, categoryId = loan, amount = "40",
                    fees = new[] { new { categoryId = interest, amount = "2" } } } }
        }), HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[1].GetGuid(), Ct));
        AssertEntries(journal, ["-40.00", "40.00", "-2.00", "2.00"]);
        Assert.Equal(loan, journal.GetProperty("entries")[1].GetProperty("accountId").GetGuid());
        Assert.Equal("58.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("book").GetString());
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "wrong", journals = new[] { funding with { effectiveAt = Later, categoryId = interest } } }),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Same_currency_transfer_moves_owned_cost_and_prices_only_new_debt_before_fees()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var source = await Account(admin, path, "SOURCE", "wallet", "asset", "NGN");
        var destination = await Account(admin, path, "DESTINATION", "wallet", "asset", "NGN");
        var fees = await Account(admin, path, "FEES", "category", "expense");
        var preview = await Read(await Post(admin, path + "/rates/preview",
            new { currency = "NGN", effectiveFrom = Start, rate = "0.6" }));
        var rate = await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        var opening = new { kind = "openingFunds", effectiveAt = Start, walletId = source, amount = "100", baseValue = "50" };
        var transfer = new
        {
            kind = "transfer", effectiveAt = Later, walletId = source, destinationWalletId = destination, amount = "150",
            fees = new[] { new { categoryId = fees, amount = "10", statementReference = "separate-fee" } }
        };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "crossing-transfer", journals = new object[] { opening, transfer }
        }), HttpStatusCode.Created);
        var detail = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[1].GetGuid(), Ct));
        AssertEntries(detail, ["-50.00", "-30.00", "80.00", "-6.00", "6.00"]);
        Assert.Equal(destination, detail.GetProperty("facts").GetProperty("destinationWalletId").GetGuid());
        var entries = detail.GetProperty("entries");
        Assert.Equal(JsonValueKind.Null, entries[0].GetProperty("ratePointId").ValueKind);
        Assert.Equal(rate.GetProperty("id").GetGuid(), entries[1].GetProperty("ratePointId").GetGuid());
        Assert.Equal("separate-fee", entries[3].GetProperty("statementReference").GetString());
        var from = await Read(await admin.GetAsync(path + "/accounts/" + source, Ct));
        var to = await Read(await admin.GetAsync(path + "/accounts/" + destination, Ct));
        Assert.Equal("-60.00", from.GetProperty("native").GetString());
        Assert.Equal("-36.00", from.GetProperty("book").GetString());
        Assert.Equal("150.00", to.GetProperty("native").GetString());
        Assert.Equal("80.00", to.GetProperty("book").GetString());
    }

    [Fact]
    public async Task Failed_event_after_transfer_rolls_back_both_positions_and_all_publication_records()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var source = await Account(admin, path, "SOURCE", "wallet", "asset", "XAF");
        var destination = await Account(admin, path, "DEST", "wallet", "asset", "XAF");
        var transfer = new { kind = "transfer", effectiveAt = Start, walletId = source, destinationWalletId = destination, amount = "10" };
        var key = Guid.NewGuid();
        await using var db = database.CreateContext();
        var before = await db.LedgerRevisions.CountAsync(x => x.OrganisationId == id, Ct);
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups", new
        {
            reference = "transaction",
            journals = new object[] { transfer, new { kind = "openingFunds", effectiveAt = Later, walletId = destination, amount = "3" } }
        }, key), HttpStatusCode.Conflict, "opening_not_first");
        var wallets = await db.LedgerAccounts.AsNoTracking().Where(x => x.OrganisationId == id && x.Kind == "wallet").ToArrayAsync(Ct);
        Assert.Equal(2, wallets.Length);
        Assert.All(wallets, x =>
        {
            Assert.Equal(0m, x.Native);
            Assert.Equal(0m, x.Book);
            Assert.Null(x.LastEffectiveAt);
        });
        Assert.False(await db.JournalGroups.AnyAsync(x => x.OrganisationId == id, Ct));
        Assert.False(await db.Journals.AnyAsync(x => x.OrganisationId == id, Ct));
        Assert.False(await db.JournalEntries.AnyAsync(x => x.OrganisationId == id, Ct));
        Assert.Equal(before, await db.LedgerRevisions.CountAsync(x => x.OrganisationId == id, Ct));
        Assert.False(await db.LedgerReceipts.AnyAsync(x => x.OrganisationId == id && x.Key == key, Ct));
        await Read(await Post(admin, path + "/groups", new { reference = "transaction", journals = new[] { transfer } }, key),
            HttpStatusCode.Created);
        Assert.Equal(-10m, (await db.LedgerAccounts.SingleAsync(x => x.OrganisationId == id && x.Id == source, Ct)).Native);
        Assert.Equal(10m, (await db.LedgerAccounts.SingleAsync(x => x.OrganisationId == id && x.Id == destination, Ct)).Native);
    }

    [Fact]
    public async Task Fully_owned_transfer_needs_no_quote_and_settles_destination_debt_at_book_cost()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var source = await Account(admin, path, "SOURCE", "wallet", "asset", "NGN");
        var destination = await Account(admin, path, "DESTINATION", "wallet", "asset", "NGN");
        var opening = new { kind = "openingFunds", effectiveAt = Start, walletId = source, amount = "100", baseValue = "50" };
        var loan = new { kind = "openingDebt", effectiveAt = Start, walletId = destination, amount = "20", baseValue = "14" };
        var transfer = new { kind = "transfer", effectiveAt = Later, walletId = source, destinationWalletId = destination, amount = "40" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "owned-transfer", journals = new object[] { opening, loan, transfer }
        }), HttpStatusCode.Created);
        var detail = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[2].GetGuid(), Ct));
        AssertEntries(detail, ["-20.00", "14.00", "10.00", "-4.00"]);
        var from = await Read(await admin.GetAsync(path + "/accounts/" + source, Ct));
        var to = await Read(await admin.GetAsync(path + "/accounts/" + destination, Ct));
        Assert.Equal("30.00", from.GetProperty("book").GetString());
        Assert.Equal("20.00", to.GetProperty("native").GetString());
        Assert.Equal("10.00", to.GetProperty("book").GetString());
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "would-borrow", journals = new[] { transfer with { amount = "61" } } }),
            HttpStatusCode.Conflict, "missing_rate");
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "same-wallet", journals = new[] { transfer with { destinationWalletId = source } } }),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Future_events_do_not_publish_or_move_the_wallet()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var future = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups", new
        {
            reference = "tomorrow",
            journals = new[] { new { kind = "openingFunds", effectiveAt = future, walletId = wallet, amount = "20" } }
        }), HttpStatusCode.BadRequest, "validation_failed");
        var groups = await Read(await admin.GetAsync(path + "/groups", Ct));
        Assert.Empty(groups.GetProperty("items").EnumerateArray());
        var account = await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct));
        Assert.Equal("0.00", account.GetProperty("native").GetString());
    }

    [Fact]
    public async Task Provider_identifiers_are_scoped_by_event_source_and_groups_are_searchable()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = Later, walletId = wallet, categoryId = cost,
            amount = "1", source = "first-provider", externalId = "123" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "matching-order",
            journals = new[] { expense, expense with { source = "second-provider" } }
        }), HttpStatusCode.Created);
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "duplicate-order", journals = new[] { expense } }),
            HttpStatusCode.Conflict, "external_id_exists");
        await Read(await Post(admin, path + "/groups",
            new { reference = "different-order", journals = new[] { expense with { externalId = "456" } } }),
            HttpStatusCode.Created);
        var matched = await Read(await admin.GetAsync(path + "/groups?reference=matching-order", Ct));
        var item = Assert.Single(matched.GetProperty("items").EnumerateArray());
        Assert.Equal(group.GetProperty("id").GetGuid(), item.GetProperty("id").GetGuid());
        await AuthenticationTests.AssertProblem(await admin.GetAsync(
            path + $"/groups?reference=different-order&after={item.GetProperty("id").GetGuid()}&revision={matched.GetProperty("revision").GetInt64()}", Ct),
            HttpStatusCode.BadRequest, "validation_failed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_refuses_empty_or_unbalanced_valuations_at_commit(bool changeIdentity)
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        await Read(await Post(admin, path + "/groups", new
        {
            reference = "balance-guard",
            journals = new[] { new { kind = "openingFunds", effectiveAt = Start, walletId = wallet, amount = "20" } }
        }), HttpStatusCode.Created);
        await using var db = database.CreateContext();
        var saved = await db.JournalValuations.SingleAsync(x => x.OrganisationId == id, Ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.JournalVersions.Where(x => x.OrganisationId == id && x.Id == saved.VersionId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Kind, "void"), Ct);
            var error = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));
            Assert.Equal("CK_JournalVersions_Void", error.ConstraintName);
        }
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            var empty = new JournalValuation
            {
                OrganisationId = id, VersionId = saved.VersionId, Revision = 1
            };
            db.JournalValuations.Add(empty);
            await db.SaveChangesAsync(Ct);
            if (changeIdentity)
                await db.JournalValuations.Where(x => x.OrganisationId == id && x.Id == empty.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Id, Guid.NewGuid()), Ct);
            var error = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));
            Assert.Equal("CK_JournalValuations_Balanced", error.ConstraintName);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.JournalEntries.Where(x => x.OrganisationId == id && x.ValuationId == saved.Id && x.Ordinal == 1)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Book, x => x.Book + 1m), Ct);
            var error = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));
            Assert.Equal("CK_JournalValuations_Balanced", error.ConstraintName);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_refuses_a_journal_version_without_its_initial_valuation(bool changeIdentity)
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        await Read(await Post(admin, path + "/groups", new
        {
            reference = "original",
            journals = new[] { new { kind = "openingFunds", effectiveAt = Start, walletId = wallet, amount = "20" } }
        }), HttpStatusCode.Created);
        await using var db = database.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var saved = await db.JournalVersions.SingleAsync(x => x.OrganisationId == id, Ct);
        var incomplete = new JournalVersion
        {
            OrganisationId = id, JournalId = saved.JournalId, Revision = 1,
            EffectiveAt = saved.EffectiveAt, Kind = saved.Kind, Facts = saved.Facts
        };
        db.JournalVersions.Add(incomplete);
        await db.SaveChangesAsync(Ct);
        if (changeIdentity)
            await db.JournalVersions.Where(x => x.OrganisationId == id && x.Id == incomplete.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Id, Guid.NewGuid()), Ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(Ct));
        Assert.Equal("CK_JournalVersions_Valuation", error.ConstraintName);
    }

    [Fact]
    public async Task Retiring_a_used_quote_replays_against_its_predecessor_without_rewriting_history()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var path = $"/v1/organisations/{await ApiKeyTests.CreateOrganisation(admin)}";
        var wallet = await Account(admin, path, "FX", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        async Task<JsonElement> Preview(string at, string? rate) =>
            await Read(await Post(admin, path + "/rates/preview", new { currency = "NGN", effectiveFrom = at, rate }));
        async Task<JsonElement> Confirm(JsonElement preview) =>
            await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        var prior = await Confirm(await Preview(Start, "0.5"));
        var original = await Confirm(await Preview(Later, "0.6"));
        var group = await Read(await Post(admin, path + "/groups", new { reference = "charge",
            journals = new[] { new { kind = "expense", effectiveAt = Later, walletId = wallet, categoryId = cost, amount = "20" } } }),
            HttpStatusCode.Created);
        var journal = path + "/journals/" + group.GetProperty("journals")[0].GetGuid();
        var preview = await Preview(Later, null);
        var impact = preview.GetProperty("impact");
        Assert.Equal("2.00", impact.GetProperty("operatingProfitChange").GetString());
        Assert.Equal("0.00", impact.GetProperty("realisedFxChange").GetString());
        Assert.Equal("2.00", impact.GetProperty("wallets")[0].GetProperty("bookChange").GetString());
        await Confirm(preview);
        var current = await Read(await admin.GetAsync(journal, Ct));
        AssertEntries(current, ["-10.00", "10.00"]);
        Assert.Equal(prior.GetProperty("id").GetGuid(), current.GetProperty("entries")[0].GetProperty("ratePointId").GetGuid());
        var old = await Read(await admin.GetAsync(journal + "?revision=" + group.GetProperty("revision").GetInt64(), Ct));
        AssertEntries(old, ["-12.00", "12.00"]);
        Assert.Equal(original.GetProperty("id").GetGuid(), old.GetProperty("entries")[0].GetProperty("ratePointId").GetGuid());
    }

    [Fact]
    public async Task Rate_replay_caps_direct_dependencies_and_downstream_transfers_without_side_effects()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}";
        var wallet = await Account(admin, path, "FX", "wallet", "asset", "NGN");
        var target = await Account(admin, path, "TARGET", "wallet", "asset", "NGN");
        var income = await Account(admin, path, "INCOME", "category", "income");
        var rate = new { currency = "NGN", effectiveFrom = Start, rate = "0.5" };
        var preview = await Read(await Post(admin, path + "/rates/preview", rate));
        await Read(await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        var sale = new { kind = "collection", effectiveAt = Later, walletId = wallet, categoryId = income, amount = "1" };
        for (var i = 0; i < 20; i++)
        {
            using var appender = app.ClerkClient(clerk);
            await Read(await Post(appender, path + "/groups", new { reference = $"batch-{i}",
                journals = Enumerable.Repeat(sale, 50).ToArray() }), HttpStatusCode.Created);
        }
        using var client = app.ClerkClient(clerk);
        var change = rate with { rate = "0.6" };
        var accepted = await Read(await Post(client, path + "/rates/preview", change));
        Assert.Equal(1000, accepted.GetProperty("impact").GetProperty("journalCount").GetInt32());
        await Read(await Post(client, path + "/groups", new { reference = "transfer", journals = new[] {
            new { kind = "transfer", walletId = wallet, destinationWalletId = target, effectiveAt = Later, amount = "1" } } }),
            HttpStatusCode.Created);
        async Task AssertRejected()
        {
            await using var db = database.CreateContext();
            var before = await Read(await client.GetAsync(path + "/accounts", Ct));
            var valuations = await db.JournalValuations.CountAsync(x => x.OrganisationId == org, Ct);
            var receipts = await db.LedgerReceipts.CountAsync(x => x.OrganisationId == org, Ct);
            await AuthenticationTests.AssertProblem(await Post(client, path + "/rates/preview", change),
                HttpStatusCode.Conflict, "replay_requires_background");
            Assert.Equal(before.GetRawText(), (await Read(await client.GetAsync(path + "/accounts", Ct))).GetRawText());
            Assert.Equal(valuations, await db.JournalValuations.CountAsync(x => x.OrganisationId == org, Ct));
            Assert.Equal(receipts, await db.LedgerReceipts.CountAsync(x => x.OrganisationId == org, Ct));
            Assert.Equal(1, await db.RatePoints.CountAsync(x => x.OrganisationId == org, Ct));
        }
        await AssertRejected();
        await Read(await Post(client, path + "/groups", new { reference = "one-more", journals = new[] { sale } }), HttpStatusCode.Created);
        await AssertRejected();
    }

    [Fact]
    public async Task Historical_rate_preview_and_confirmation_reprice_the_debt_without_changing_old_history()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var provider = await Account(admin, path, "PROVIDER", "wallet", "asset", "NGN");
        var cost = await Account(admin, path, "COST", "category", "expense");
        async Task<HttpResponseMessage> ConfirmRate(string rate)
        {
            var preview = await Read(await Post(admin, path + "/rates/preview",
                new { currency = "NGN", effectiveFrom = Start, rate }));
            return await Post(admin, path + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() });
        }
        var schedule = await Read(await ConfirmRate("0.6"));
        var expense = new { kind = "expense", effectiveAt = Later, walletId = provider, categoryId = cost, amount = "150" };
        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "crossing-zero",
            journals = new object[]
            {
                new { kind = "openingFunds", effectiveAt = Start, walletId = provider, amount = "100", baseValue = "50" },
                expense
            }
        }), HttpStatusCode.Created);
        var detail = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[1].GetGuid(), Ct));
        AssertEntries(detail, ["-50.00", "-30.00", "90.00", "-10.00"]);
        Assert.Equal(schedule.GetProperty("id").GetGuid(), detail.GetProperty("entries")[0].GetProperty("ratePointId").GetGuid());
        var proposal = await Read(await Post(admin, path + "/rates/preview",
            new { currency = "NGN", effectiveFrom = Start, rate = "0.7" }));
        var impact = proposal.GetProperty("impact");
        Assert.Equal(1, impact.GetProperty("journalCount").GetInt32());
        Assert.Equal("-15.00", impact.GetProperty("operatingProfitChange").GetString());
        Assert.Equal("10.00", impact.GetProperty("realisedFxChange").GetString());
        var change = Assert.Single(impact.GetProperty("wallets").EnumerateArray());
        Assert.Equal("0.00", change.GetProperty("nativeChange").GetString());
        Assert.Equal("-5.00", change.GetProperty("bookChange").GetString());
        var original = group.GetProperty("revision").GetInt64();
        Assert.Equal(original, (await Read(await admin.GetAsync(path + "/accounts/" + provider, Ct))).GetProperty("revision").GetInt64());
        var key = Guid.NewGuid();
        var confirmation = new { previewId = proposal.GetProperty("previewId").GetGuid() };
        var changed = await Read(await Post(admin, path + "/rates/confirm", confirmation, key));
        Assert.Equal(changed.GetRawText(), (await Read(await Post(admin, path + "/rates/confirm", confirmation, key))).GetRawText());
        var journal = path + "/journals/" + group.GetProperty("journals")[1].GetGuid();
        var restated = await Read(await admin.GetAsync(journal, Ct));
        AssertEntries(restated, ["-50.00", "-35.00", "105.00", "-20.00"]);
        Assert.Equal(changed.GetProperty("id").GetGuid(), restated.GetProperty("entries")[0].GetProperty("ratePointId").GetGuid());
        Assert.Equal(detail.GetRawText(), (await Read(await admin.GetAsync(journal + "?revision=" + original, Ct))).GetRawText());
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/rates/preview",
            new { currency = "NGN", effectiveFrom = Start, rate = (string?)null }), HttpStatusCode.Conflict, "missing_rate");
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "backdated", journals = new[] { expense with { effectiveAt = Start } } }),
            HttpStatusCode.Conflict, "replay_required");
        var wallet = await Read(await admin.GetAsync(path + "/accounts/" + provider, Ct));
        Assert.Equal("-50.00", wallet.GetProperty("native").GetString());
        Assert.Equal("-35.00", wallet.GetProperty("book").GetString());
    }

    [Fact]
    public async Task Foreign_collection_requires_a_quote_and_rounds_only_the_economic_residual()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "NGN");
        var sales = await Account(admin, path, "SALES", "category", "income");
        var fees = await Account(admin, path, "FEES", "category", "expense");
        var input = new
        {
            kind = "collection", effectiveAt = Start, walletId = wallet, categoryId = sales,
            amount = "0.06", fees = new[] { new { categoryId = fees, amount = "0.05" } }, rate = (string?)null
        };
        var key = Guid.NewGuid();
        await AuthenticationTests.AssertProblem(await Post(admin, path + "/groups",
            new { reference = "rounding", journals = new[] { input } }, key),
            HttpStatusCode.Conflict, "missing_rate");
        var accepted = await Read(await Post(admin, path + "/groups",
            new { reference = "rounding", journals = new[] { input with { rate = "0.5" } } }, key), HttpStatusCode.Created);
        var retry = await Read(await Post(admin, path + "/groups",
            new { reference = "rounding", journals = new[] { input with { rate = "0.5000" } } }, key), HttpStatusCode.Created);
        Assert.Equal(accepted.GetRawText(), retry.GetRawText());
        var route = path + "/journals/" + accepted.GetProperty("journals")[0].GetGuid();
        var detail = await Read(await admin.GetAsync(route, Ct));
        AssertEntries(detail, ["0.00", "0.02", "-0.03", "0.01"]);
        Assert.Equal("0.01", detail.GetProperty("entries")[0].GetProperty("native").GetString());
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync(route + "?revision=" + (accepted.GetProperty("revision").GetInt64() - 1), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_failed_second_event_leaves_no_group_or_balance_and_a_retry_survives_key_rotation()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var cost = await Account(admin, path, "COST", "category", "expense");
        var opening = new { kind = "openingFunds", effectiveAt = Start, walletId = wallet, amount = "20" };
        var key = Guid.NewGuid();
        var initialKey = await ApiKeyTests.Create(admin, id, scopes: ["financial:write"]);
        using var integration = ApiKeyTests.KeyClient(app, initialKey.Token);
        await AuthenticationTests.AssertProblem(await Post(integration, path + "/groups", new
        {
            reference = "journal-rollback",
            journals = new[] { opening, opening with { effectiveAt = Later } }
        }, key), HttpStatusCode.Conflict, "opening_not_first");
        var empty = await Read(await admin.GetAsync(path + "/groups", Ct));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal("0.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
        var request = new
        {
            reference = "journal-rollback",
            journals = new object[] { opening, new { kind = "expense", effectiveAt = Later, walletId = wallet, categoryId = cost, amount = "5" } }
        };
        var posted = await Read(await Post(integration, path + "/groups", request, key), HttpStatusCode.Created);
        using var replacement = ApiKeyTests.KeyClient(app,
            (await ApiKeyTests.Create(admin, id, scopes: ["financial:write"])).Token);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.DeleteAsync(path + "/api-keys/" + initialKey.Key.Id, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(integration, path + "/groups", request, key)).StatusCode);
        var retry = await Read(await Post(replacement, path + "/groups", request, key), HttpStatusCode.Created);
        Assert.Equal(posted.GetRawText(), retry.GetRawText());
        Assert.Equal(HttpStatusCode.Forbidden, (await replacement.GetAsync(path + "/groups", Ct)).StatusCode);
        Assert.Equal("15.00", (await Read(await admin.GetAsync(path + "/accounts/" + wallet, Ct))).GetProperty("native").GetString());
        await using var db = database.CreateContext();
        var audit = await db.AuditEvents.SingleAsync(x => x.OrganisationId == id && x.Action == "journalGroup.created", Ct);
        Assert.Equal($"api-key:{initialKey.Key.Id}", audit.ActorId);
    }

    [Fact]
    public async Task Journal_errors_identify_the_event_and_fee_and_reads_include_zero_net_facts()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{id}";
        var wallet = await Account(admin, path, "WALLET", "wallet", "asset", "XAF");
        var sales = await Account(admin, path, "SALES", "category", "income");
        var fees = await Account(admin, path, "FEES", "category", "expense");
        var collection = new
        {
            kind = "collection", effectiveAt = Start, walletId = wallet, categoryId = sales, amount = "1",
            fees = new[] { new { categoryId = fees, amount = "1" } }, source = "processor", externalId = "reference-1"
        };
        var missingWallet = await Read(await Post(admin, path + "/groups", new
        {
            reference = "invalid-wallet", journals = new[] { collection with { walletId = Guid.Empty } }
        }), HttpStatusCode.BadRequest);
        Assert.True(missingWallet.GetProperty("errors").TryGetProperty("journals[0].walletId", out _));
        var missingFee = await Read(await Post(admin, path + "/groups", new
        {
            reference = "invalid-fee", journals = new[] { collection,
                collection with { fees = [new { categoryId = Guid.Empty, amount = "1" }] } }
        }), HttpStatusCode.BadRequest);
        Assert.True(missingFee.GetProperty("errors").TryGetProperty("journals[1].fees[0].categoryId", out _));
        var invalidCategory = await Read(await Post(admin, path + "/groups", new
        {
            reference = "invalid-classification", journals = new[] { collection with { fees = [new { categoryId = sales, amount = "1" }] } }
        }), HttpStatusCode.BadRequest);
        Assert.True(invalidCategory.GetProperty("errors").TryGetProperty("journals[0].fees[0].categoryId", out _));
        var reordered = await Read(await Post(admin, path + "/groups?replay=true", new
        {
            reference = "invalid-historical-fee",
            journals = new[] { collection with { effectiveAt = Later },
                collection with { externalId = "reference-2", fees = [new { categoryId = sales, amount = "1" }] } }
        }), HttpStatusCode.BadRequest);
        Assert.True(reordered.GetProperty("errors").TryGetProperty("journals[1].fees[0].categoryId", out _));
        foreach (var field in new[] { "walletId", "destinationWalletId" })
        {
            var invalid = await Read(await Post(admin, path + "/groups?replay=true", new
            {
                reference = "invalid-historical-wallet",
                journals = new object[] { collection with { effectiveAt = Later },
                    new { kind = "transfer", effectiveAt = Start, amount = "1",
                        walletId = field == "walletId" ? sales : wallet,
                        destinationWalletId = field == "destinationWalletId" ? sales : wallet } }
            }), HttpStatusCode.BadRequest);
            Assert.True(invalid.GetProperty("errors").TryGetProperty($"journals[1].{field}", out _));
        }

        var group = await Read(await Post(admin, path + "/groups", new
        {
            reference = "net-zero", journals = new[] { collection }
        }), HttpStatusCode.Created);
        var journal = await Read(await admin.GetAsync(path + "/journals/" + group.GetProperty("journals")[0].GetGuid(), Ct));
        Assert.Equal("processor", journal.GetProperty("source").GetString());
        Assert.Equal("reference-1", journal.GetProperty("externalId").GetString());
        Assert.Equal(wallet, journal.GetProperty("facts").GetProperty("walletId").GetGuid());
        Assert.Equal("1.00", journal.GetProperty("facts").GetProperty("amount").GetString());
        Assert.DoesNotContain(journal.GetProperty("entries").EnumerateArray(),
            entry => entry.GetProperty("accountId").GetGuid() == wallet);
    }

    private static void AssertEntries(JsonElement journal, string[] entries) =>
        Assert.Equal(entries, journal.GetProperty("entries").EnumerateArray()
            .Select(x => x.GetProperty("book").GetString()).ToArray());

    private static async Task<Guid> Account(HttpClient client, string path, string code, string kind,
        string classification, string? currency = null, string? role = null) =>
        (await Read(await Post(client, path + "/accounts", new { code, name = code, kind, classification, currency, role }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object input, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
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
}
