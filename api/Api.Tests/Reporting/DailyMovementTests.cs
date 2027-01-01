using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Data;
using Api.Ledger;
using Api.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Reporting;

[Collection("Postgres")]
public sealed class DailyMovementTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Day = "2026-10-01";
    private const string FirstInstant = "2026-10-01T04:00:00Z";
    private const string NextInstant = "2026-10-02T04:00:00Z";

    [Fact]
    public async Task Published_empty_batches_and_replay_revision_identity_are_immutable()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await CreateOrganisationAsync(admin);
        await CreateAccountAsync(admin, $"/v1/organisations/{org}", "CASH", "wallet", "asset", "XAF");
        await using var db = database.CreateContext();
        var source = await db.LedgerRevisions.Where(x => x.OrganisationId == org).MaxAsync(x => x.Number, Ct);
        var batch = new ValuationBatch { OrganisationId = org, SourceRevision = source };
        db.ValuationBatches.Add(batch);
        await db.SaveChangesAsync(Ct);
        db.LedgerRevisions.Add(new LedgerRevision
        {
            OrganisationId = org, Number = source + 1, ActorId = "test", Operation = "journals.replayed",
            RecordedAt = app.Clock.GetUtcNow(), ChangedIds = []
        });
        batch.PublishedRevision = source + 1;
        await db.SaveChangesAsync(Ct);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ValuationBatches
            .Where(x => x.OrganisationId == org && x.Id == batch.Id).ExecuteDeleteAsync(Ct));
        foreach (var (number, operation) in new[] { (source, "journals.replayed"), (source + 1, "other") })
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.LedgerRevisions
                .Where(x => x.OrganisationId == org && x.Number == number)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Operation, operation), Ct));
        Assert.True(await db.ValuationBatches.AnyAsync(x => x.OrganisationId == org && x.PublishedRevision == source + 1, Ct));
    }

    [Fact]
    public async Task Monthly_totals_require_all_days_at_one_revision_and_keep_the_last_complete_month()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        var org = await CreateOrganisationAsync(admin, "UTC");
        var root = $"/v1/organisations/{org}";
        var daily = root + "/reports/daily-movements";
        var month = root + "/reports/monthly-operating?month=2026-02";
        var wallet = await CreateAccountAsync(admin, root, "BANK", "wallet", "asset", "XAF");
        var income = await CreateAccountAsync(admin, root, "SALES", "category", "income");
        var sale = new { kind = "collection", effectiveAt = "2026-02-28T23:59:59Z", walletId = wallet, categoryId = income, amount = "12.34" };
        var group = await ReadAsync(await PostAsync(admin, root + "/groups", new { reference = "sale", journals = new[] { sale } }), HttpStatusCode.Created);
        var original = group.GetProperty("revision").GetInt64();
        for (var day = 1; day <= 27; day++)
            await ReadAsync(await PostAsync(admin, daily, new { date = $"2026-02-{day:00}" }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(month, Ct)).StatusCode);
        await ReadAsync(await PostAsync(admin, daily, new { date = "2026-02-28" }), HttpStatusCode.Created);
        await ReadAsync(await PostAsync(admin, root + "/groups", new { reference = "more", journals = new[] { sale } }), HttpStatusCode.Created);
        await ReadAsync(await PostAsync(admin, daily, new { date = "2026-02-28" }), HttpStatusCode.Created);
        var page = await ReadAsync(await member.GetAsync(month, Ct));
        Assert.Equal(original, page.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(original + 1, page.GetProperty("ledgerRevision").GetInt64());
        Assert.Equal("12.34", page.GetProperty("operating").GetProperty("profit").GetString());
        Assert.Equal(28, page.GetProperty("days").GetArrayLength());
        Assert.Equal("0.00", page.GetProperty("days")[0].GetProperty("operating").GetProperty("income").GetString());
        Assert.Equal("12.34", page.GetProperty("days")[27].GetProperty("operating").GetProperty("income").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(month + $"&revision={original + 1}", Ct)).StatusCode);
        using var other = app.ClerkClient($"org_{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(month, Ct)).StatusCode);
    }

    [Fact]
    public async Task Published_local_day_has_half_open_boundaries_and_separate_native_and_book_totals()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        using var member = app.ClerkClient(clerk, "member");
        var commands = new ReportCommands();
        await using var observed = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(commands))));
        using var publisher = observed.CreateClient();
        publisher.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + app.IssueToken(clerk));
        var id = await CreateOrganisationAsync(admin, "US/Eastern");
        var root = $"/v1/organisations/{id}";
        var route = root + "/reports/daily-movements";
        var wallet = await CreateAccountAsync(admin, root, "WALLET", "wallet", "asset", "NGN");
        var cost = await CreateAccountAsync(admin, root, "COST", "category", "expense");
        var group = await ReadAsync(await PostAsync(admin, root + "/groups", new
        {
            reference = "reporting-boundary",
            journals = new object[]
            {
                new { kind = "openingFunds", effectiveAt = "2026-10-01T03:59:59Z", walletId = wallet, amount = "100", baseValue = "50" },
                new { kind = "expense", effectiveAt = FirstInstant, walletId = wallet, categoryId = cost, amount = "20", rate = "0.6" },
                new { kind = "expense", effectiveAt = NextInstant, walletId = wallet, categoryId = cost, amount = "10", rate = "0.7" }
            }
        }), HttpStatusCode.Created);
        var selected = group.GetProperty("revision").GetInt64();
        var allTime = root + "/reports/all-time-operating";
        var activity = (await ReadAsync(await member.GetAsync(allTime, Ct))).GetProperty("operating");
        Assert.Equal("-19.00", activity.GetProperty("profit").GetString());
        Assert.Equal("4.00", activity.GetProperty("realisedFx").GetString());
        await AuthenticationTests.AssertProblem(await member.GetAsync($"{allTime}?revision={selected + 1}", Ct),
            HttpStatusCode.BadRequest, "validation_failed");
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(route + "?date=" + Day, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(member, route, new { date = Day })).StatusCode);

        var key = Guid.NewGuid();
        var published = await ReadAsync(await PostAsync(publisher, route, new { date = Day }, key), HttpStatusCode.Created);
        Assert.True(commands.CandidateReads > 0);
        var candidateReads = commands.CandidateReads;
        var replay = await ReadAsync(await PostAsync(publisher, route, new { date = Day }, key), HttpStatusCode.Created);
        Assert.Equal(candidateReads, commands.CandidateReads);
        await AuthenticationTests.AssertProblem(await PostAsync(publisher, route, new { date = "2026-10-02" }, key),
            HttpStatusCode.Conflict, "idempotency_conflict");
        Assert.Equal(candidateReads, commands.CandidateReads);
        Assert.Equal(published.GetRawText(), replay.GetRawText());
        Assert.Equal(selected, published.GetProperty("sourceRevision").GetInt64());

        var firstPage = await ReadAsync(await member.GetAsync(route + $"?date={Day}&limit=1", Ct));
        Assert.Single(firstPage.GetProperty("items").EnumerateArray());
        var totals = firstPage.GetProperty("operating");
        Assert.Equal("0.00", totals.GetProperty("income").GetString());
        Assert.Equal("12.00", totals.GetProperty("expenses").GetString());
        Assert.Equal("-12.00", totals.GetProperty("profit").GetString());
        Assert.Equal("2.00", totals.GetProperty("realisedFx").GetString());
        Assert.Equal(selected, firstPage.GetProperty("ledgerRevision").GetInt64());
        var next = firstPage.GetProperty("next").GetGuid();
        using var readKey = ApiKeyTests.KeyClient(app, (await ApiKeyTests.Create(admin, id)).Token);
        var publicationId = firstPage.GetProperty("id").GetGuid();
        var secondPage = await ReadAsync(await readKey.GetAsync(route + $"?date={Day}&publicationId={publicationId}&after={next}", Ct));
        var items = firstPage.GetProperty("items").EnumerateArray().Concat(secondPage.GetProperty("items").EnumerateArray()).ToArray();
        Assert.Equal(3, items.Length);
        var movement = items.Single(x => x.GetProperty("accountId").GetGuid() == wallet);
        Assert.Equal("NGN", movement.GetProperty("currency").GetString());
        Assert.Equal("20.00", movement.GetProperty("nativeCredit").GetString());
        Assert.Equal("0.00", movement.GetProperty("nativeDebit").GetString());
        Assert.Equal("-20.00", movement.GetProperty("nativeNet").GetString());
        Assert.Equal("10.00", movement.GetProperty("bookCredit").GetString());
        Assert.Equal("-10.00", movement.GetProperty("bookNet").GetString());
        Assert.Equal("12.00", items.Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("bookDebit").GetString());
        Assert.Equal("US/Eastern", firstPage.GetProperty("timeZone").GetString());
        Assert.Equal("XAF", firstPage.GetProperty("baseCurrency").GetString());
        using var outsider = app.ClerkClient($"org_{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(route + "?date=" + Day, Ct)).StatusCode);
    }

    [Fact]
    public async Task Operating_profit_includes_both_fees_but_not_opening_equity()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await CreateOrganisationAsync(admin);
        var root = $"/v1/organisations/{id}";
        var route = root + "/reports/daily-movements";
        var wallet = await CreateAccountAsync(admin, root, "WALLET", "wallet", "asset", "XAF");
        var sales = await CreateAccountAsync(admin, root, "SALES", "category", "income");
        var cost = await CreateAccountAsync(admin, root, "COST", "category", "expense");
        var fees = await CreateAccountAsync(admin, root, "FEES", "category", "expense");
        var allTime = root + "/reports/all-time-operating";
        var empty = await ReadAsync(await admin.GetAsync(allTime, Ct));
        Assert.Equal("0.00", empty.GetProperty("operating").GetProperty("profit").GetString());
        var sale = await ReadAsync(await PostAsync(admin, root + "/groups", new
        {
            reference = "operating-margin",
            journals = new object[]
            {
                new { kind = "openingFunds", effectiveAt = FirstInstant, walletId = wallet, amount = "100" },
                new { kind = "collection", effectiveAt = FirstInstant, walletId = wallet, categoryId = sales,
                    amount = "7210", fees = new[] { new { categoryId = fees, amount = "72" } } },
                new { kind = "expense", effectiveAt = FirstInstant, walletId = wallet, categoryId = cost,
                    amount = "7000", fees = new[] { new { categoryId = fees, amount = "70" } } }
            }
        }), HttpStatusCode.Created);
        var pin = sale.GetProperty("revision").GetInt64();
        var current = await ReadAsync(await admin.GetAsync(allTime, Ct));
        Assert.Equal("68.00", current.GetProperty("operating").GetProperty("profit").GetString());
        await ReadAsync(await PostAsync(admin, route, new { date = Day }), HttpStatusCode.Created);
        var page = await ReadAsync(await admin.GetAsync(route + $"?date={Day}&limit=1", Ct));
        var totals = page.GetProperty("operating");
        Assert.Equal("7210.00", totals.GetProperty("income").GetString());
        Assert.Equal("7142.00", totals.GetProperty("expenses").GetString());
        Assert.Equal("68.00", totals.GetProperty("profit").GetString());
        Assert.Equal("0.00", totals.GetProperty("realisedFx").GetString());
        var change = new { journalId = sale.GetProperty("journals")[2].GetGuid(), expectedVersion = pin, @void = true };
        await ReadAsync(await PostAsync(admin, root + "/corrections", new { reason = "void expense", changes = new[] { change } }));
        var revised = await ReadAsync(await admin.GetAsync(allTime, Ct));
        Assert.Equal("7138.00", revised.GetProperty("operating").GetProperty("profit").GetString());
        var pinned = await ReadAsync(await admin.GetAsync($"{allTime}?revision={pin}", Ct));
        Assert.Equal(totals.GetRawText(), pinned.GetProperty("operating").GetRawText());
    }

    [Fact]
    public async Task Publication_bounds_candidate_batches_and_counts_equal_instants_once()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = app.ClerkClient(clerk);
        var id = await CreateOrganisationAsync(admin);
        var root = $"/v1/organisations/{id}";
        var route = root + "/reports/daily-movements";
        var wallet = await CreateAccountAsync(admin, root, "WALLET", "wallet", "asset", "XAF");
        var cost = await CreateAccountAsync(admin, root, "COST", "category", "expense");
        var expense = new { kind = "expense", effectiveAt = FirstInstant, walletId = wallet, categoryId = cost, amount = "1" };
        for (var batch = 0; batch < 11; batch++)
            await ReadAsync(await PostAsync(admin, root + "/groups", new
            {
                reference = $"batch-{batch}", journals = Enumerable.Repeat(expense, 50).ToArray()
            }), HttpStatusCode.Created);
        var commands = new ReportCommands();
        await using var observed = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(commands))));
        using var publisher = observed.CreateClient();
        publisher.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + app.IssueToken(clerk));
        await ReadAsync(await PostAsync(publisher, route, new { date = Day }), HttpStatusCode.Created);
        Assert.True(commands.CandidateReads >= 2);
        Assert.InRange(commands.LargestValuationBatch, 1, 512);
        var page = await ReadAsync(await admin.GetAsync(route + "?date=" + Day, Ct));
        Assert.Equal("550.00", page.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("bookDebit").GetString());
    }

    [Fact]
    public async Task Unavailable_organisation_time_zone_prevents_publication_with_a_dependency_error()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await CreateOrganisationAsync(admin);
        await using var db = database.CreateContext();
        await db.Organisations.Where(x => x.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.TimeZone, "Test/MissingTimeZone"), Ct);
        var route = $"/v1/organisations/{id}/reports/daily-movements";
        await AuthenticationTests.AssertProblem(await PostAsync(admin, route, new { date = Day }),
            HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
        Assert.False(await db.DailyMovementReports.AnyAsync(x => x.OrganisationId == id, Ct));
    }

    [Fact]
    public async Task Concurrent_publishers_create_one_empty_snapshot_and_reject_an_open_day()
    {
        await using var first = new FoundationFactory(database.ConnectionString);
        await using var second = new FoundationFactory(database.ConnectionString);
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = first.ClerkClient(clerk);
        using var other = second.ClerkClient(clerk);
        var id = await CreateOrganisationAsync(admin);
        var route = $"/v1/organisations/{id}/reports/daily-movements";
        var today = TimeZoneInfo.ConvertTime(first.Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        await AuthenticationTests.AssertProblem(await PostAsync(admin, route,
            new { date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }),
            HttpStatusCode.BadRequest, "validation_failed");
        var results = await Task.WhenAll(PostAsync(admin, route, new { date = Day }), PostAsync(other, route, new { date = Day }));
        await ReadAsync(Assert.Single(results, x => x.StatusCode == HttpStatusCode.Created), HttpStatusCode.Created);
        await AuthenticationTests.AssertProblem(Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "report_already_published");
        var page = await ReadAsync(await admin.GetAsync(route + "?date=" + Day, Ct));
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(0, page.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("sourceRecordedAt").ValueKind);
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.DailyMovementReports.CountAsync(x => x.OrganisationId == id, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restated_version_leaves_prior_snapshot_intact_and_replaces_the_day_contribution(bool staged)
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var id = await CreateOrganisationAsync(admin);
        var root = $"/v1/organisations/{id}";
        var route = root + "/reports/daily-movements";
        var wallet = await CreateAccountAsync(admin, root, "WALLET", "wallet", "asset", "NGN");
        var cost = await CreateAccountAsync(admin, root, "COST", "category", "expense");
        var preview = await ReadAsync(await PostAsync(admin, root + "/rates/preview",
            new { currency = "NGN", effectiveFrom = FirstInstant, rate = "0.6" }));
        await ReadAsync(await PostAsync(admin, root + "/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        var group = await ReadAsync(await PostAsync(admin, root + "/groups", new
        {
            reference = "restated-movement",
            journals = new object[]
            {
                new { kind = "openingFunds", effectiveAt = "2026-10-01T03:59:59Z", walletId = wallet, amount = "100", baseValue = "50" },
                new { kind = "expense", effectiveAt = FirstInstant, walletId = wallet, categoryId = cost, amount = "20" }
            }
        }), HttpStatusCode.Created);
        var old = group.GetProperty("revision").GetInt64();
        var initial = await ReadAsync(await PostAsync(admin, route, new { date = Day }), HttpStatusCode.Created);
        app.Clock.Advance(TimeSpan.FromSeconds(2));

        // Model the outputs of rate replay and an effective-date correction.
        await using var db = database.CreateContext();
        var version = await db.JournalVersions.SingleAsync(x => x.OrganisationId == id && x.Kind == "expense", Ct);
        var valuation = await db.JournalValuations.SingleAsync(x => x.OrganisationId == id && x.VersionId == version.Id, Ct);
        var entries = await db.JournalEntries.Where(x => x.OrganisationId == id && x.ValuationId == valuation.Id).ToArrayAsync(Ct);
        var batch = new ValuationBatch { OrganisationId = id, SourceRevision = old };
        var repriced = new JournalValuation { OrganisationId = id, VersionId = version.Id,
            Revision = staged ? null : old + 1, BatchId = staged ? batch.Id : null };
        var repricedEntries = entries.Select(entry => new JournalEntry
        {
            OrganisationId = id, ValuationId = repriced.Id, Ordinal = entry.Ordinal, AccountId = entry.AccountId,
            Currency = entry.Currency, Native = entry.AccountId == wallet ? entry.Native : entry.AccountId == cost ? 14m : -4m,
            Book = entry.AccountId == wallet ? entry.Book : entry.AccountId == cost ? 14m : -4m,
            Economic = entry.AccountId == wallet ? -14m : entry.AccountId == cost ? 14m : 0m
        }).ToArray();
        db.JournalValuations.Add(repriced);
        db.JournalEntries.AddRange(repricedEntries);
        var journal = root + "/journals/" + version.JournalId;
        if (staged)
        {
            db.ValuationBatches.Add(batch);
            await db.SaveChangesAsync(Ct);
            await using (var rejected = database.CreateContext())
            await using (var tx = await rejected.Database.BeginTransactionAsync(Ct))
            {
                rejected.LedgerRevisions.Add(Revision(old + 1, "journals.replayed"));
                await rejected.SaveChangesAsync(Ct);
                var missing = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => tx.CommitAsync(Ct));
                Assert.Contains("same transaction", missing.MessageText);
            }
            await using (var rejected = database.CreateContext())
            await using (var tx = await rejected.Database.BeginTransactionAsync(Ct))
            {
                rejected.LedgerRevisions.Add(Revision(old + 1, "unrelated"));
                await rejected.SaveChangesAsync(Ct);
                var mismatch = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                    rejected.ValuationBatches.Where(x => x.OrganisationId == id && x.Id == batch.Id)
                        .ExecuteUpdateAsync(set => set.SetProperty(x => x.PublishedRevision, old + 1), Ct));
                Assert.Contains("dedicated replay revision", mismatch.MessageText);
            }
            var privateResult = await ReadAsync(await admin.GetAsync(journal, Ct));
            Assert.Equal(old, privateResult.GetProperty("revision").GetInt64());
            Assert.Equal("12.00", privateResult.GetProperty("entries").EnumerateArray()
                .Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("book").GetString());
            batch.PublishedRevision = old + 1;
        }
        db.LedgerRevisions.Add(Revision(old + 1, staged ? "journals.replayed" : "journal.revalued"));
        await db.SaveChangesAsync(Ct);
        var published = await ReadAsync(await admin.GetAsync(journal, Ct));
        Assert.Equal(old + 1, published.GetProperty("revision").GetInt64());
        Assert.Equal("14.00", published.GetProperty("entries").EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("book").GetString());
        if (staged)
        {
            var immutable = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.JournalEntries.Where(x => x.OrganisationId == id && x.ValuationId == repriced.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.StatementReference, "changed"), Ct));
            Assert.Contains("immutable", immutable.MessageText);
            var republish = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.ValuationBatches.Where(x => x.OrganisationId == id && x.Id == batch.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.PublishedRevision, (long?)null), Ct));
            Assert.Contains("republished", republish.MessageText);
        }
        var latestComplete = await ReadAsync(await admin.GetAsync(route + "?date=" + Day, Ct));
        Assert.Equal(old, latestComplete.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(old + 1, latestComplete.GetProperty("ledgerRevision").GetInt64());
        await ReadAsync(await PostAsync(admin, route, new { date = Day }), HttpStatusCode.Created);
        var repricedDay = await ReadAsync(await admin.GetAsync(route + "?date=" + Day, Ct));
        Assert.Equal("-14.00", repricedDay.GetProperty("operating").GetProperty("profit").GetString());
        Assert.Equal("14.00", repricedDay.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("bookDebit").GetString());

        var replacement = new JournalVersion
        {
            OrganisationId = id, JournalId = version.JournalId, Revision = old + 2,
            EffectiveAt = new DateTimeOffset(2026, 10, 2, 4, 0, 0, TimeSpan.Zero),
            Kind = version.Kind, Facts = version.Facts
        };
        var priced = new JournalValuation { OrganisationId = id, VersionId = replacement.Id, Revision = replacement.Revision };
        db.LedgerRevisions.Add(Revision(replacement.Revision, "journal.corrected"));
        db.JournalVersions.Add(replacement);
        db.JournalValuations.Add(priced);
        db.JournalEntries.AddRange(repricedEntries.Select(entry => new JournalEntry
        {
            OrganisationId = id, ValuationId = priced.Id, Ordinal = entry.Ordinal, AccountId = entry.AccountId,
            Currency = entry.Currency, Native = entry.Native, Book = entry.Book, Economic = entry.Economic
        }));
        await db.SaveChangesAsync(Ct);

        await ReadAsync(await PostAsync(admin, route, new { date = Day }), HttpStatusCode.Created);
        await ReadAsync(await PostAsync(admin, route, new { date = "2026-10-02" }), HttpStatusCode.Created);
        var rebuilt = await ReadAsync(await admin.GetAsync(route + "?date=" + Day, Ct));
        Assert.Equal(old + 2, rebuilt.GetProperty("sourceRevision").GetInt64());
        Assert.Empty(rebuilt.GetProperty("items").EnumerateArray());
        var original = await ReadAsync(await admin.GetAsync(route + $"?date={Day}&revision={old}", Ct));
        Assert.Equal(3, original.GetProperty("items").GetArrayLength());
        var token = initial.GetProperty("id").GetGuid();
        var asPublished = await ReadAsync(await admin.GetAsync(route + $"?date={Day}&publicationId={token}", Ct));
        Assert.Equal("-12.00", asPublished.GetProperty("operating").GetProperty("profit").GetString());
        Assert.Equal(old, asPublished.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync(route + $"?date=2026-10-02&publicationId={token}", Ct)).StatusCode);
        var movedDay = await ReadAsync(await admin.GetAsync(route + "?date=2026-10-02", Ct));
        Assert.Equal("14.00", movedDay.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetGuid() == cost).GetProperty("bookDebit").GetString());

        var statement = root + $"/accounts/{cost}/statement?from={FirstInstant}&until={NextInstant}";
        var moved = await ReadAsync(await admin.GetAsync(statement, Ct));
        Assert.Empty(moved.GetProperty("items").EnumerateArray());
        Assert.Equal("0.00", moved.GetProperty("closingBook").GetString());
        var nextRange = root + $"/accounts/{cost}/statement?from={NextInstant}&until=2026-10-03T04:00:00Z";
        var current = await ReadAsync(await admin.GetAsync(nextRange, Ct));
        Assert.Equal("0.00", current.GetProperty("openingBook").GetString());
        Assert.Equal("14.00", current.GetProperty("closingBook").GetString());
        Assert.Equal("14.00", current.GetProperty("items")[0].GetProperty("runningBook").GetString());

        db.LedgerRevisions.Add(Revision(old + 3, "journal.voided"));
        db.JournalVersions.Add(new JournalVersion
        {
            OrganisationId = id, JournalId = version.JournalId, Revision = old + 3,
            EffectiveAt = replacement.EffectiveAt, Kind = "void", Facts = "{}"
        });
        await db.SaveChangesAsync(Ct);
        var voided = await ReadAsync(await admin.GetAsync(nextRange, Ct));
        Assert.Empty(voided.GetProperty("items").EnumerateArray());
        Assert.Equal("0.00", voided.GetProperty("openingBook").GetString());
        Assert.Equal("0.00", voided.GetProperty("closingBook").GetString());
        foreach (var (rev, expected) in new[] { (old, "12.00"), (old + 1, "14.00") })
        {
            var pinned = await ReadAsync(await admin.GetAsync(statement + $"&revision={rev}", Ct));
            Assert.Equal("0.00", pinned.GetProperty("openingBook").GetString());
            Assert.Equal(expected, pinned.GetProperty("closingBook").GetString());
            Assert.Equal(expected, Assert.Single(pinned.GetProperty("items").EnumerateArray()).GetProperty("runningBook").GetString());
            var later = await ReadAsync(await admin.GetAsync(nextRange + $"&revision={rev}", Ct));
            Assert.Equal(expected, later.GetProperty("openingBook").GetString());
            Assert.Equal(expected, later.GetProperty("closingBook").GetString());
        }

        LedgerRevision Revision(long number, string operation) => new()
        {
            OrganisationId = id, Number = number, RecordedAt = app.Clock.GetUtcNow(),
            ActorId = "test", Operation = operation, ChangedIds = [version.JournalId]
        };
    }

    private static async Task<Guid> CreateOrganisationAsync(HttpClient client, string timeZone = "America/New_York") =>
        (await ReadAsync(await client.PostAsJsonAsync("/v1/organisations/current",
            new { baseCurrency = "XAF", timeZone }, Ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<Guid> CreateAccountAsync(HttpClient client, string path, string code, string kind,
        string classification, string? currency = null) =>
        (await ReadAsync(await PostAsync(client, path + "/accounts", new { code, name = code, kind, classification, currency }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object input, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    }

    private sealed class ReportCommands : DbCommandInterceptor
    {
        public int CandidateReads { get; private set; }
        public int LargestValuationBatch { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("""FROM "JournalVersions" AS newer""", StringComparison.Ordinal))
                CandidateReads++;
            if (command.CommandText.Contains("JOIN LATERAL", StringComparison.Ordinal))
                LargestValuationBatch = Math.Max(LargestValuationBatch,
                    command.Parameters.Cast<DbParameter>().Select(x => (x.Value as Guid[])?.Length ?? 0).Max());
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
