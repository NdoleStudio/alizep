using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.IdentityModel.Tokens.Jwt;
using Api.Reporting;
using Api.Tests.Support;
using CloudTasksClient = Google.Cloud.Tasks.V2.CloudTasksClient;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Api.Tests.Reporting;

[Collection("Postgres")]
public sealed class ReportJobTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rate_job_stages_impact_only_until_the_initiating_admin_confirms_the_pinned_preview()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReportJobs:CorrectionsEnabled", "true");
            builder.ConfigureTestServices(services => services.AddSingleton<IReportQueue>(queue));
        });
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.OK, Guid? key = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
            using var response = await admin.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        var wallet = (await Post("/accounts", new { code = "FX", name = "FX", kind = "wallet", classification = "asset", currency = "NGN" }, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        for (var i = 0; i < 33; i++)
            await Post("/accounts", new { code = $"FX{i}", name = $"Idle {i}", kind = "wallet", classification = "asset", currency = "NGN" }, HttpStatusCode.Created);
        var sales = (await Post("/accounts", new { code = "S", name = "Sales", kind = "category", classification = "income" }, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var quote = new { currency = "NGN", effectiveFrom = "2026-10-01T00:00:00Z", rate = "0.5" };
        var preview = await Post("/rates/preview", quote);
        await Post("/rates/confirm", new { previewId = preview.GetProperty("previewId").GetGuid() });
        var sale = new { kind = "collection", walletId = wallet, categoryId = sales, amount = "1", effectiveAt = quote.effectiveFrom };
        JsonElement posted = default;
        for (var i = 0; i < 3; i++)
            posted = await Post("/groups", new { reference = $"batch-{i}", journals = Enumerable.Repeat(sale, 50).ToArray() }, HttpStatusCode.Created);
        var old = posted.GetProperty("revision").GetInt64();
        var job = await Post("/rates/preview-jobs", quote with { rate = "0.7" }, HttpStatusCode.Accepted);
        var id = job.GetProperty("id").GetGuid();
        var path = $"/rates/preview-jobs/{id}";
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{root}/correction-jobs/{id}", Ct)).StatusCode);
        var early = await Post(path + "/confirm", new { }, HttpStatusCode.Conflict);
        Assert.Equal("preview_not_ready", early.GetProperty("code").GetString());
        await using var db = database.CreateContext();
        await db.CorrectionJobs.Where(x => x.OrganisationId == org && x.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, "failed")
                .SetProperty(x => x.Failure, "delivery_exhausted").SetProperty(x => x.Attempts, 8), Ct);
        using var resume = new HttpRequestMessage(HttpMethod.Post, $"{root}/correction-jobs/{id}/resume");
        resume.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var resumed = await admin.SendAsync(resume, Ct);
        Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
        Assert.Equal(root + path, resumed.Headers.Location?.OriginalString);
        var competing = await Post("/rates/preview-jobs", quote with { rate = "0.9" }, HttpStatusCode.Accepted);
        var first = queue.Deliveries.Last(x => x.JobId == id);
        await PushCorrectionOnFreshHost(first, queue);
        var checkpoint = await db.CorrectionJobs.AsNoTracking().SingleAsync(x => x.Id == id, Ct);
        Assert.Equal("queued", checkpoint.State);
        Assert.Equal(0, checkpoint.Evaluated);
        using var progress = JsonDocument.Parse(checkpoint.Progress);
        Assert.InRange(progress.RootElement.GetProperty("balances").EnumerateObject().Count(), 1, 33);
        Assert.False(await db.JournalValuations.AnyAsync(x => x.BatchId == id, Ct));
        for (var i = 0; i < queue.Deliveries.Count && i < 10; i++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(queue.Deliveries[i], Ct);
        }
        var ready = await admin.GetFromJsonAsync<JsonElement>(root + path, Ct);
        Assert.Equal("preview", ready.GetProperty("state").GetString());
        Assert.Equal(150, ready.GetProperty("evaluated").GetInt32());
        Assert.Equal(34, ready.GetProperty("preview").GetProperty("impact").GetProperty("wallets").GetArrayLength());
        Assert.Equal("30.00", ready.GetProperty("preview").GetProperty("impact").GetProperty("operatingProfitChange").GetString());
        async Task<string?> Book() => (await admin.GetFromJsonAsync<JsonElement>($"{root}/accounts/{wallet}", Ct)).GetProperty("book").GetString();
        Assert.Equal("75.00", await Book());
        using var other = host.CreateClient();
        other.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk, mutate: claims => claims["sub"] = "another_admin"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(root + path, Ct)).StatusCode);
        using var denied = new HttpRequestMessage(HttpMethod.Post, root + path + "/confirm") { Content = JsonContent.Create(new { }) };
        denied.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(denied, Ct)).StatusCode);
        using var member = app.ClerkClient(clerk, "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(root + path, Ct)).StatusCode);
        var command = Guid.NewGuid();
        var result = await Post(path + "/confirm", new { }, HttpStatusCode.OK, command);
        Assert.Equal(result.GetRawText(), (await Post(path + "/confirm", new { }, HttpStatusCode.OK, command)).GetRawText());
        Assert.Equal(old + 1, result.GetProperty("revision").GetInt64());
        Assert.Equal("105.00", await Book());
        var stale = await Post($"/rates/preview-jobs/{competing.GetProperty("id")}/confirm", new { }, HttpStatusCode.Conflict);
        Assert.Equal("stale_revision", stale.GetProperty("code").GetString());
        var journal = root + "/journals/" + posted.GetProperty("journals")[0].GetGuid();
        var updated = await admin.GetFromJsonAsync<JsonElement>(journal, Ct);
        Assert.Equal(result.GetProperty("id").GetGuid(), updated.GetProperty("entries")[0].GetProperty("ratePointId").GetGuid());
        var previous = await admin.GetFromJsonAsync<JsonElement>(journal + "?revision=" + old, Ct);
        Assert.Equal("0.50", previous.GetProperty("entries")[0].GetProperty("book").GetString());
        var again = await Post("/rates/preview", quote with { rate = "0.8" });
        Assert.Equal("15.00", again.GetProperty("impact").GetProperty("operatingProfitChange").GetString());
        var staleId = competing.GetProperty("id").GetGuid();
        Assert.Equal(150, await db.JournalValuations.CountAsync(x => x.BatchId == staleId, Ct));
        for (var i = 0; i < 2; i++)
        {
            await using var recovery = host.Services.CreateAsyncScope();
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        }
        Assert.False(await db.JournalValuations.AnyAsync(x => x.BatchId == staleId, Ct));
        Assert.Equal(150, await db.JournalValuations.CountAsync(x => x.BatchId == id, Ct));
    }

    [Fact]
    public async Task Historical_group_and_append_jobs_keep_new_journals_private_until_publication()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReportJobs:CorrectionsEnabled", "true");
            builder.ConfigureTestServices(services => services.AddSingleton<IReportQueue>(queue));
        });
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.Created, Guid? command = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", (command ?? Guid.NewGuid()).ToString());
            using var response = await admin.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task Deliver(Guid id, Func<Task> afterFirst)
        {
            for (var i = 0; i < queue.Deliveries.Count && i < 30; i++)
            {
                var message = queue.Deliveries[i];
                if (message.JobId != id) continue;
                await PushCorrectionOnFreshHost(message, queue);
                if (message.Chunk == 0)
                {
                    var progress = await admin.GetFromJsonAsync<JsonElement>($"{root}/correction-jobs/{id}", Ct);
                    Assert.Equal("queued", progress.GetProperty("state").GetString());
                    Assert.Equal(1, progress.GetProperty("completedChunks").GetInt32());
                    await afterFirst();
                }
            }
            var status = await admin.GetFromJsonAsync<JsonElement>($"{root}/correction-jobs/{id}", Ct);
            Assert.Equal("completed", status.GetProperty("state").GetString());
        }
        var wallet = (await Post("/accounts", new { code = "W", name = "Bank", kind = "wallet", classification = "asset", currency = "XAF" })).GetProperty("id").GetGuid();
        var sales = (await Post("/accounts", new { code = "S", name = "Sales", kind = "category", classification = "income" })).GetProperty("id").GetGuid();
        var sale = new { kind = "collection", effectiveAt = "2026-10-01T00:00:00Z", walletId = wallet, categoryId = sales, amount = "10" };
        for (var i = 0; i < 3; i++)
            await Post("/groups", new { reference = $"later-{i}", journals = Enumerable.Repeat(sale with { effectiveAt = "2026-10-03T00:00:00Z" }, 50).ToArray() });
        var group = new { reference = "earlier", source = "bank", externalId = "order", journals = new[] { sale } };
        var key = Guid.NewGuid();
        var receipt = await Post("/correction-jobs/groups", group, HttpStatusCode.Accepted, key);
        Assert.Equal(receipt.GetRawText(), (await Post("/correction-jobs/groups", group, HttpStatusCode.Accepted, key)).GetRawText());
        var groupId = receipt.GetProperty("groupId").GetGuid();
        var original = receipt.GetProperty("journals")[0].GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{root}/groups/{groupId}", Ct)).StatusCode);
        await Deliver(receipt.GetProperty("id").GetGuid(), async () =>
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{root}/groups/{groupId}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{root}/journals/{original}", Ct)).StatusCode);
            var before = await admin.GetFromJsonAsync<JsonElement>($"{root}/accounts/{wallet}", Ct);
            Assert.Equal("1500.00", before.GetProperty("native").GetString());
        });
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{root}/groups/{groupId}", Ct)).StatusCode);
        var duplicate = await Post("/correction-jobs/groups", group, HttpStatusCode.Conflict);
        Assert.Equal("external_id_exists", duplicate.GetProperty("code").GetString());
        var refund = new { kind = "customerRefund", refundOf = original, effectiveAt = "2026-10-02T00:00:00Z", walletId = wallet, amount = "6" };
        var append = $"/correction-jobs/groups/{groupId}/journals";
        var queued = await Post(append, refund, HttpStatusCode.Accepted);
        Assert.Equal(groupId, queued.GetProperty("groupId").GetGuid());
        await Deliver(queued.GetProperty("id").GetGuid(), async () =>
        {
            var reserved = queued.GetProperty("journals")[0].GetGuid();
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{root}/journals/{reserved}", Ct)).StatusCode);
            var existing = await admin.GetFromJsonAsync<JsonElement>($"{root}/groups/{groupId}", Ct);
            Assert.Equal(original, Assert.Single(existing.GetProperty("journals").EnumerateArray()).GetGuid());
            var before = await admin.GetFromJsonAsync<JsonElement>($"{root}/accounts/{wallet}", Ct);
            Assert.Equal("1510.00", before.GetProperty("native").GetString());
        });
        var excessive = await Post(append, refund, HttpStatusCode.Conflict);
        Assert.Equal("refund_exceeds_original", excessive.GetProperty("code").GetString());
        var balance = await admin.GetFromJsonAsync<JsonElement>($"{root}/accounts/{wallet}", Ct);
        Assert.Equal("1504.00", balance.GetProperty("native").GetString());
    }

    [Fact]
    public async Task Background_correction_publishes_over_a_thousand_valuations_once_without_partial_reads()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReportJobs:CorrectionsEnabled", "true");
            builder.ConfigureTestServices(services => services.AddSingleton<IReportQueue>(queue));
        });
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.Created, Guid? key = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new("Bearer", app.IssueToken(clerk));
            request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
            using var response = await admin.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        var wallet = (await Post("/accounts", new { code = "FX", name = "FX", kind = "wallet", classification = "asset", currency = "NGN" }))
            .GetProperty("id").GetGuid();
        var cost = (await Post("/accounts", new { code = "C", name = "Cost", kind = "category", classification = "expense" }))
            .GetProperty("id").GetGuid();
        var opening = new { kind = "openingFunds", effectiveAt = "2026-10-01T00:00:00Z", walletId = wallet, amount = "2000", baseValue = "1000" };
        var initial = await Post("/groups", new { reference = "first", journals = new[] { opening } });
        var expense = new { kind = "expense", effectiveAt = "2026-10-02T00:00:00Z", walletId = wallet, categoryId = cost, amount = "1", rate = "0.6" };
        JsonElement last = default;
        for (var i = 0; i < 20; i++)
            last = await Post("/groups", new { reference = $"later-{i}", journals = Enumerable.Repeat(expense, 50).ToArray() });
        var revision = last.GetProperty("revision").GetInt64();
        var correction = new { reason = "Opening cost", changes = new[] { new
        {
            journalId = initial.GetProperty("journals")[0].GetGuid(),
            expectedVersion = initial.GetProperty("revision").GetInt64(), replacement = opening with { baseValue = "1400" }
        } } };
        var key = Guid.NewGuid();
        async Task<HttpResponseMessage> Submit(HttpClient client)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, root + "/correction-jobs")
            {
                Content = JsonContent.Create(correction)
            };
            message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await client.SendAsync(message, Ct);
        }
        using var disabled = app.ClerkClient(clerk);
        using var readerOnly = app.ClerkClient(clerk, "member");
        await AuthenticationTests.AssertProblem(await Submit(disabled), HttpStatusCode.ServiceUnavailable, "jobs_unavailable");
        Assert.Equal(HttpStatusCode.Forbidden, (await Submit(readerOnly)).StatusCode);
        var receipt = await Post("/correction-jobs", correction, HttpStatusCode.Accepted, key);
        Assert.Equal(receipt.GetRawText(), (await Post("/correction-jobs", correction, HttpStatusCode.Accepted, key)).GetRawText());
        var job = receipt.GetProperty("id").GetGuid();
        Assert.Equal(revision, receipt.GetProperty("sourceRevision").GetInt64());
        var first = Assert.Single(queue.Deliveries);
        Assert.True(first.Correction);
        using var outsider = app.ClerkClient($"org_{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{root}/correction-jobs/{job}", Ct)).StatusCode);
        async Task Run(ReportDelivery delivery)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(delivery, Ct);
        }
        await Task.WhenAll(Run(first), PushCorrectionOnFreshHost(first, queue));
        await using var db = database.CreateContext();
        Assert.True(await db.JournalValuations.AnyAsync(x => x.OrganisationId == org && x.BatchId == job, Ct));
        Assert.Equal(revision, await db.LedgerRevisions.Where(x => x.OrganisationId == org).MaxAsync(x => x.Number, Ct));
        var journal = root + "/journals/" + last.GetProperty("journals")[0].GetGuid();
        async Task<string?> Book(string suffix)
        {
            using var reader = app.ClerkClient(clerk, "member");
            var posting = await reader.GetFromJsonAsync<JsonElement>(journal + suffix, Ct);
            return posting.GetProperty("entries")[0].GetProperty("book").GetString();
        }
        Assert.Equal("-0.50", await Book(""));
        var competitor = await Post("/correction-jobs", correction, HttpStatusCode.Accepted);
        var competingId = competitor.GetProperty("id").GetGuid();
        var competing = queue.Deliveries.Single(x => x.JobId == competingId);
        await PushCorrectionOnFreshHost(competing, queue);
        for (var index = 1; index < queue.Deliveries.Count && index < 50; index++) await Run(queue.Deliveries[index]);
        await Run(first);
        using var member = app.ClerkClient(clerk, "member");
        var status = await member.GetFromJsonAsync<JsonElement>($"{root}/correction-jobs/{job}", Ct);
        Assert.Equal("completed", status.GetProperty("state").GetString());
        Assert.Equal(revision + 1, status.GetProperty("publishedRevision").GetInt64());
        var stale = await member.GetFromJsonAsync<JsonElement>($"{root}/correction-jobs/{competingId}", Ct);
        Assert.Equal("failed", stale.GetProperty("state").GetString());
        Assert.Equal("stale_revision", stale.GetProperty("failure").GetString());
        Assert.False(await db.ValuationBatches.AnyAsync(x => x.Id == competingId && x.PublishedRevision != null, Ct));
        var abandoned = await db.JournalValuations.CountAsync(x => x.OrganisationId == org && x.BatchId == competingId, Ct);
        Assert.True(abandoned > 128);
        await using (var recovery = host.Services.CreateAsyncScope())
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        Assert.Equal(abandoned - 128, await db.JournalValuations.CountAsync(x => x.OrganisationId == org && x.BatchId == competingId, Ct));
        for (var remaining = abandoned - 128; remaining >= 0; remaining -= 128)
        {
            await using var recovery = host.Services.CreateAsyncScope();
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        }
        Assert.False(await db.JournalValuations.AnyAsync(x => x.BatchId == competingId, Ct));
        Assert.Equal("-0.70", await Book(""));
        Assert.Equal("-0.50", await Book($"?revision={revision}"));
        var position = await member.GetFromJsonAsync<JsonElement>($"{root}/accounts/{wallet}", Ct);
        Assert.Equal("700.00", position.GetProperty("book").GetString());
        Assert.Equal(1000, await db.JournalValuations.CountAsync(x => x.OrganisationId == org && x.BatchId == job, Ct));
        Assert.Equal(revision + 1, await db.LedgerRevisions.Where(x => x.OrganisationId == org).MaxAsync(x => x.Number, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Correction_recovers_after_dispatch_exhaustion_and_replays_a_same_instant_transfer_in_sequence(bool disable)
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue();
        await using var host = app.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReportJobs:CorrectionsEnabled", "true");
            builder.ConfigureTestServices(services => services.AddSingleton<IReportQueue>(queue));
        });
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.Created)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var response = await admin.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        async Task<Guid> Wallet(string code) => (await Post("/accounts", new { code, name = code,
            kind = "wallet", classification = "asset", currency = "NGN" })).GetProperty("id").GetGuid();
        var source = await Wallet("A");
        var target = await Wallet("B");
        var cost = (await Post("/accounts", new { code = "C", name = "Cost", kind = "category", classification = "expense" }))
            .GetProperty("id").GetGuid();
        const string at = "2026-10-02T12:00:00Z";
        var opening = new { kind = "openingFunds", effectiveAt = at, walletId = source, amount = "100", baseValue = "50" };
        var first = await Post("/groups", new
        {
            reference = "connected",
            journals = new object[]
            {
                opening, opening with { walletId = target, amount = "40", baseValue = "20" },
                new { kind = "transfer", effectiveAt = at, walletId = source, destinationWalletId = target, amount = "60" },
                new { kind = "expense", effectiveAt = at, walletId = target, categoryId = cost, amount = "20", rate = "0.6" }
            }
        });
        var request = new { reason = "Opening price", changes = new[] { new
        {
            journalId = first.GetProperty("journals")[0].GetGuid(), expectedVersion = first.GetProperty("revision").GetInt64(),
            replacement = opening with { baseValue = "70" }
        } } };
        queue.Available = disable;
        var receipt = await Post("/correction-jobs", request, HttpStatusCode.Accepted);
        var job = receipt.GetProperty("id").GetGuid();
        queue.Available = false;
        if (disable)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(Assert.Single(queue.Deliveries), Ct);
        }
        var other = disable ? default : await Post("/correction-jobs", request, HttpStatusCode.Accepted);
        var path = $"/correction-jobs/{job}";
        for (var attempt = 0; attempt < 8; attempt++)
        {
            app.Clock.Advance(TimeSpan.FromMinutes(6));
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        }
        var failed = await admin.GetFromJsonAsync<JsonElement>(root + path, Ct);
        Assert.Equal("delivery_exhausted", failed.GetProperty("failure").GetString());
        if (disable)
        {
            await using var db = database.CreateContext();
            Assert.True(await db.JournalValuations.AnyAsync(x => x.BatchId == job, Ct));
            await db.Organisations.Where(x => x.Id == org).ExecuteUpdateAsync(set => set.SetProperty(x => x.DisabledAt, app.Clock.GetUtcNow()), Ct);
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
            var retired = await db.CorrectionJobs.SingleAsync(x => x.Id == job, Ct);
            Assert.Equal("organisation_disabled", retired.Failure);
            Assert.Equal("{}", retired.Progress);
            Assert.False(await db.JournalValuations.AnyAsync(x => x.BatchId == job, Ct));
            Assert.Equal(retired.SourceRevision, await db.LedgerRevisions.Where(x => x.OrganisationId == org).MaxAsync(x => x.Number, Ct));
            return;
        }
        queue.Available = true;
        await Post(path + "/resume", new { }, HttpStatusCode.Accepted);
        for (var index = 0; index < queue.Deliveries.Count && index < 5; index++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(queue.Deliveries[index], Ct);
        }
        var completed = await admin.GetFromJsonAsync<JsonElement>(root + path, Ct);
        Assert.Equal("completed", completed.GetProperty("state").GetString());
        Assert.Equal(2, completed.GetProperty("completedChunks").GetInt32());
        var balance = await admin.GetFromJsonAsync<JsonElement>($"{root}/accounts/{target}", Ct);
        Assert.Equal("80.00", balance.GetProperty("native").GetString());
        Assert.Equal("49.60", balance.GetProperty("book").GetString());
        await using (var recovery = host.Services.CreateAsyncScope())
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        var abandoned = await admin.GetFromJsonAsync<JsonElement>($"{root}/correction-jobs/{other.GetProperty("id")}", Ct);
        Assert.Equal("stale_revision", abandoned.GetProperty("failure").GetString());
    }

    [Fact]
    public async Task Month_request_reuses_existing_days_and_pins_missing_jobs_until_the_month_is_complete()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        using var member = host.CreateClient();
        member.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk, "member"));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var jobs = root + "/reports/jobs";
        var month = jobs + "/month";
        var report = root + "/reports/monthly-operating?month=2026-02";
        var key = Guid.NewGuid();
        async Task<HttpResponseMessage> Queue(HttpClient client, Guid command, string value = "2026-02")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, month) { Content = JsonContent.Create(new { month = value }) };
            request.Headers.Add("Idempotency-Key", command.ToString());
            return await client.SendAsync(request, Ct);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Queue(member, key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Queue(admin, key, "9999-12")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Start(admin, root + "/reports/daily-movements", Guid.NewGuid(), "2026-02-01")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Start(admin, jobs, Guid.NewGuid(), "2026-02-02")).StatusCode);
        using var accepted = await Queue(admin, key);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var receipt = await accepted.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(26, receipt.GetProperty("created").GetInt32());
        var statusPath = $"{month}?month=2026-02&revision={receipt.GetProperty("sourceRevision")}";
        var status = await member.GetFromJsonAsync<JsonElement>(statusPath, Ct);
        Assert.Equal(27, status.GetProperty("pending").GetInt32());
        Assert.Equal(1, status.GetProperty("published").GetInt32());
        Assert.Equal(0, (await (await Queue(admin, Guid.NewGuid())).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("created").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(report, Ct)).StatusCode);
        using var create = new HttpRequestMessage(HttpMethod.Post, root + "/accounts")
        {
            Content = JsonContent.Create(new { code = "BANK", name = "Cash", kind = "wallet", classification = "asset", currency = "XAF" })
        };
        create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, (await admin.SendAsync(create, Ct)).StatusCode);
        Assert.Equal(receipt.GetRawText(), (await (await Queue(admin, key)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetRawText());
        await using var db = database.CreateContext();
        var ids = await db.ReportJobs.Where(x => x.OrganisationId == org).Select(x => x.Id).ToArrayAsync(Ct);
        Assert.Equal(27, ids.Length);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        }
        var messages = queue.Deliveries.Where(x => ids.Contains(x.JobId)).ToArray();
        Assert.Equal(27, messages.Length);
        foreach (var delivery in messages)
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(delivery, Ct);
        }
        var result = await member.GetFromJsonAsync<JsonElement>(report, Ct);
        Assert.Equal(receipt.GetProperty("sourceRevision").GetInt64(), result.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(28, result.GetProperty("days").GetArrayLength());
        var completed = await member.GetFromJsonAsync<JsonElement>(statusPath, Ct);
        Assert.Equal(28, completed.GetProperty("published").GetInt32());
        Assert.Equal(0, completed.GetProperty("pending").GetInt32());
    }

    [Fact]
    public async Task Disabled_jobs_never_issue_an_unexecutable_receipt()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        using var admin = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}/reports/jobs";
        var day = await admin.GetFromJsonAsync<JsonElement>($"{path}?date=2026-10-01", Ct);
        Assert.False(day.GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{path}?date=not-a-date", Ct)).StatusCode);
        await AuthenticationTests.AssertProblem(await Start(admin, path, Guid.NewGuid()), HttpStatusCode.ServiceUnavailable,
            "jobs_unavailable");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/internal/reports/recover", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Job_reads_are_organisation_scoped_and_only_clerk_admins_can_start_or_resume()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}/reports/jobs";
        using var start = await Start(admin, path, Guid.NewGuid());
        var id = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using var member = app.ClerkClient(clerk, "member");
        using var key = ApiKeyTests.KeyClient(app, (await ApiKeyTests.Create(admin, org)).Token);
        foreach (var (reader, denied) in new[] { (member, HttpStatusCode.Forbidden), (key, HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{path}/{id}", Ct)).StatusCode);
            var day = await reader.GetFromJsonAsync<JsonElement>($"{path}?date=2026-10-01", Ct);
            Assert.Equal(id, day.GetProperty("job").GetProperty("id").GetGuid());
            Assert.Equal(denied, (await Start(reader, path, Guid.NewGuid())).StatusCode);
            Assert.Equal(denied, (await Start(reader, $"{path}/{id}/resume", Guid.NewGuid())).StatusCode);
        }
        using var outsider = app.ClerkClient($"org_{Guid.NewGuid():N}");
        var other = await ApiKeyTests.CreateOrganisation(outsider);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{path}/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{path}?date=2026-10-01", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/v1/organisations/{other}/reports/jobs/{id}", Ct)).StatusCode);
        Assert.Single(queue.Deliveries);
    }

    [Fact]
    public async Task Queue_retries_client_initialisation_after_transient_failure()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var attempts = 0;
        await using var host = app.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ReportJobs:Enabled", "true");
            builder.UseSetting("ReportJobs:Origin", "https://jobs.alizep.test");
            builder.UseSetting("ReportJobs:Queue", "projects/test/locations/test/queues/test");
            builder.UseSetting("ReportJobs:TaskIdentity", "tasks@alizep-test.iam.gserviceaccount.com");
            builder.UseSetting("ReportJobs:RecoveryIdentity", "scheduler@alizep-test.iam.gserviceaccount.com");
            builder.ConfigureTestServices(services => services.AddSingleton<Func<CancellationToken, Task<CloudTasksClient>>>(async token =>
            {
                if (++attempts == 1)
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("Offline credential provider");
            }));
        });
        var queue = host.Services.GetRequiredService<IReportQueue>();
        var delivery = new ReportDelivery(Guid.NewGuid(), Guid.NewGuid(), 0, 1);
        var stalled = queue.EnqueueAsync(delivery, Ct);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var blocked = queue.EnqueueAsync(delivery, waiting.Token);
        await waiting.CancelAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => blocked.WaitAsync(TimeSpan.FromSeconds(2), Ct));
        Assert.False(stalled.IsCompleted);
        await Assert.ThrowsAsync<HttpRequestException>(() => stalled.WaitAsync(TimeSpan.FromSeconds(8), Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => queue.EnqueueAsync(delivery, Ct));
        Assert.Equal(2, attempts);
    }

    private const string Origin = "https://jobs.alizep.test";
    private const string Worker = "tasks@alizep-test.iam.gserviceaccount.com";
    private const string Scheduler = "scheduler@alizep-test.iam.gserviceaccount.com";

    private async Task PushCorrectionOnFreshHost(ReportDelivery delivery, TestQueue queue)
    {
        Assert.True(delivery.Correction);
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "offline-google" };
        await using var app = new FoundationFactory(database.ConnectionString);
        await using var worker = app.WithWebHostBuilder(builder =>
        {
            ConfigureWorker(builder, signingKey, queue);
            builder.UseSetting("ReportJobs:CorrectionsEnabled", "true");
        });
        using var client = worker.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", WorkerToken(signingKey, Worker));
        using var response = await client.PostAsJsonAsync("/internal/reports/process", delivery, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static void ConfigureWorker(IWebHostBuilder builder, SecurityKey signingKey, TestQueue? queue = null)
    {
        builder.UseSetting("ReportJobs:Enabled", "true");
        builder.UseSetting("ReportJobs:Origin", Origin);
        builder.UseSetting("ReportJobs:Queue", "projects/test/locations/test/queues/test");
        builder.UseSetting("ReportJobs:TaskIdentity", Worker);
        builder.UseSetting("ReportJobs:RecoveryIdentity", Scheduler);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IReportQueue>(queue ?? new TestQueue());
            services.PostConfigure<JwtBearerOptions>("ReportWorker", options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = "https://accounts.google.com" };
                configuration.SigningKeys.Add(signingKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
        });
    }

    private static string WorkerToken(SecurityKey signingKey, string who, string audience = Origin) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "https://accounts.google.com", audience: audience, expires: DateTime.UtcNow.AddMinutes(1),
            claims: [new("email", who), new("email_verified", "true")],
            signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)));

    [Fact]
    public async Task Internal_workers_require_their_designated_identity_and_exact_audience()
    {
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "offline-google" };
        await using var app = new FoundationFactory(database.ConnectionString);
        await using var host = app.WithWebHostBuilder(builder => ConfigureWorker(builder, signingKey));
        using var client = host.CreateClient();
        async Task<HttpStatusCode> Send(string action, string token)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/internal/reports/" + action)
            {
                Content = JsonContent.Create(new ReportDelivery(Guid.NewGuid(), Guid.NewGuid(), 0, 1))
            };
            message.Headers.Authorization = new("Bearer", token);
            using var response = await client.SendAsync(message, Ct);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Send("process", app.IssueToken("org_test")));
        Assert.Equal(HttpStatusCode.Unauthorized, await Send("process", WorkerToken(signingKey, Worker, Origin + "/")));
        Assert.Equal(HttpStatusCode.Forbidden, await Send("process", WorkerToken(signingKey, Scheduler)));
        Assert.Equal(HttpStatusCode.Forbidden, await Send("recover", WorkerToken(signingKey, Worker)));
        Assert.Equal(HttpStatusCode.NoContent, await Send("process", WorkerToken(signingKey, Worker)));
        Assert.Equal(HttpStatusCode.NoContent, await Send("recover", WorkerToken(signingKey, Scheduler)));
    }

    [Fact]
    public async Task Chunks_resume_after_expired_dispatch_without_exposing_partial_or_mixed_revision_rows()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}";
        var day = root + "/reports/daily-movements?date=2026-10-01";
        async Task<JsonElement> Post(string path, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var response = await admin.SendAsync(request, Ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
        var wallet = await Post("/accounts", new { code = "W", name = "Wallet", kind = "wallet", classification = "asset", currency = "XAF" });
        var cost = await Post("/accounts", new { code = "C", name = "Cost", kind = "category", classification = "expense" });
        var expense = new { kind = "expense", effectiveAt = "2026-10-01T12:00:00Z", walletId = wallet.GetProperty("id").GetGuid(),
            categoryId = cost.GetProperty("id").GetGuid(), amount = "1" };
        for (var i = 0; i < 11; i++)
            await Post("/groups", new { reference = $"batch-{i}", journals = Enumerable.Repeat(expense, 50).ToArray() });
        var receipt = await Post("/reports/jobs", new { date = "2026-10-01" });
        var jobId = receipt.GetProperty("id").GetGuid();
        var initial = Assert.Single(queue.Deliveries);
        async Task Run(ReportDelivery? delivery)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<ReportJobRunner>();
            if (delivery is null) await runner.RecoverAsync(Ct);
            else await runner.ProcessAsync(delivery, Ct);
        }
        for (var delay = 0; delay < 9; delay++)
        {
            app.Clock.Advance(TimeSpan.FromMinutes(6));
            await Run(null);
        }
        var replacement = queue.Deliveries.Last(x => x.JobId == jobId);
        Assert.True(replacement.Dispatch > initial.Dispatch);
        await using var db = database.CreateContext();
        Assert.False(await db.ReportSubtotals.AnyAsync(x => x.JobId == jobId, Ct));
        // The original message was only delayed, not lost. It can still claim the pending chunk.
        await using (var first = host.Services.CreateAsyncScope())
        await using (var second = host.Services.CreateAsyncScope())
        {
            var a = first.ServiceProvider.GetRequiredService<IReportJobRepository>();
            var b = second.ServiceProvider.GetRequiredService<IReportJobRepository>();
            var stalled = await a.ClaimAsync(initial, app.Clock.GetUtcNow(), Ct);
            Assert.NotNull(stalled);
            var batch = await a.ComputeAsync(stalled, TimeZoneInfo.Utc, Ct);
            app.Clock.Advance(TimeSpan.FromMinutes(4));
            await Run(null);
            var current = await b.ClaimAsync(replacement, app.Clock.GetUtcNow(), Ct);
            Assert.NotNull(current);
            Assert.NotEqual(stalled.Dispatch, current.Dispatch);
            Assert.False(await a.ApplyAsync(initial with { Dispatch = stalled.Dispatch }, batch, app.Clock.GetUtcNow(), Ct));
            var unchanged = await a.FindAsync(org, jobId, Ct);
            Assert.NotNull(unchanged);
            Assert.Equal(0, unchanged.Chunk);
            Assert.Null(unchanged.PublicationId);
            Assert.False(await db.ReportSubtotals.AnyAsync(x => x.JobId == jobId, Ct));
            Assert.True(await b.ApplyAsync(replacement with { Dispatch = current.Dispatch }, batch, app.Clock.GetUtcNow(), Ct));
            await second.ServiceProvider.GetRequiredService<ReportJobRunner>().DispatchAsync(org, jobId, Ct);
        }
        Assert.Equal(2, await db.ReportSubtotals.CountAsync(x => x.JobId == jobId, Ct));
        await Task.WhenAll(Run(replacement), Run(replacement));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(day, Ct)).StatusCode);
        await Post("/groups", new { reference = "during-job", journals = new[] { expense } });
        var final = Assert.Single(queue.Deliveries, x => x.JobId == jobId && x.Chunk == 1);
        var now = app.Clock.GetUtcNow();
        await host.DisposeAsync();

        // A fresh instance receives only the delivery, not the previous host's queue or services.
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "offline-google" };
        await using var restarted = new FoundationFactory(database.ConnectionString);
        restarted.Clock.Advance(now - restarted.Clock.GetUtcNow());
        await using var worker = restarted.WithWebHostBuilder(builder => ConfigureWorker(builder, signingKey));
        using var client = worker.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", WorkerToken(signingKey, Worker));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await client.PostAsJsonAsync("/internal/reports/process", final, Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        client.DefaultRequestHeaders.Authorization = new("Bearer", restarted.IssueToken(clerk));
        var page = await client.GetFromJsonAsync<JsonElement>(day, Ct);
        Assert.Equal(jobId, page.GetProperty("id").GetGuid());
        Assert.Equal(1, await db.DailyMovementReports.CountAsync(x => x.OrganisationId == org, Ct));
        Assert.Equal(receipt.GetProperty("sourceRevision").GetInt64(), page.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(page.GetProperty("sourceRevision").GetInt64() + 1, page.GetProperty("ledgerRevision").GetInt64());
        Assert.Equal("550.00", page.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetGuid() == expense.categoryId).GetProperty("bookDebit").GetString());
        Assert.Equal("-550.00", page.GetProperty("operating").GetProperty("profit").GetString());
        Assert.Equal(2, await db.ReportSubtotals.CountAsync(x => x.JobId == jobId, Ct));
        Assert.False(await db.DailyMovementRows.AnyAsync(x => x.OrganisationId == org, Ct));
    }

    [Fact]
    public async Task Recovery_prunes_only_superseded_rows_in_bounded_batches()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue { Available = true };
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken($"org_{Guid.NewGuid():N}"));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}/reports";
        await using var db = database.CreateContext();
        var accounts = Enumerable.Range(1, 513).Select(i => new Api.Ledger.LedgerAccount
        {
            OrganisationId = org, Code = $"C{i}", Name = $"Cost {i}", Kind = "category", Classification = "expense", Currency = "XAF"
        }).ToArray();
        db.LedgerAccounts.AddRange(accounts);
        await db.SaveChangesAsync(Ct);
        var totals = accounts.Select(x => new DailyMovementTotal(x.Id, "XAF", 1, 1, 1, 1)).ToArray();
        async Task<ReportDelivery> Apply(string date, ReportBatch batch)
        {
            using var start = await Start(admin, root + "/jobs", Guid.NewGuid(), date);
            start.EnsureSuccessStatusCode();
            var delivery = queue.Deliveries.Last();
            await using var scope = host.Services.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<IReportJobRepository>();
            var claim = await jobs.ClaimAsync(delivery, app.Clock.GetUtcNow(), Ct);
            Assert.NotNull(claim);
            await jobs.ApplyAsync(delivery with { Dispatch = claim.Dispatch }, batch, app.Clock.GetUtcNow(), Ct);
            return delivery;
        }
        var keep = await Apply("2026-09-30", new ReportBatch([totals[0]], null, null));
        var discard = await Apply("2026-10-01", new ReportBatch(totals, app.Clock.GetUtcNow(), Guid.NewGuid()));
        using var winner = await Start(admin, root + "/daily-movements", Guid.NewGuid());
        winner.EnsureSuccessStatusCode();
        var publication = (await winner.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var runner = scope.ServiceProvider.GetRequiredService<ReportJobRunner>();
            await runner.DispatchAsync(org, discard.JobId, Ct);
            await runner.ProcessAsync(queue.Deliveries.Last(), Ct);
        }
        Assert.Equal(513, await db.ReportSubtotals.CountAsync(x => x.JobId == discard.JobId, Ct));
        foreach (var remaining in new[] { 1, 0 })
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
            Assert.Equal(remaining, await db.ReportSubtotals.CountAsync(x => x.JobId == discard.JobId, Ct));
            var job = await db.ReportJobs.AsNoTracking().SingleAsync(x => x.Id == discard.JobId, Ct);
            Assert.Equal(remaining > 0, job.CleanupPending);
            Assert.Equal(publication, job.PublicationId);
            Assert.True(await db.DailyMovementReports.AnyAsync(x => x.Id == publication, Ct));
            Assert.True(await db.ReportSubtotals.AnyAsync(x => x.JobId == keep.JobId, Ct));
        }
    }

    [Fact]
    public async Task Exhausted_delivery_is_visible_and_resume_uses_a_new_fence()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue();
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var path = $"/v1/organisations/{org}/reports/jobs";
        var start = await Start(admin, path, Guid.NewGuid());
        var id = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        for (var attempt = 0; attempt < 8; attempt++)
        {
            app.Clock.Advance(TimeSpan.FromMinutes(6));
            await using var recovery = host.Services.CreateAsyncScope();
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().DispatchAsync(org, id, Ct);
        }
        var failed = await admin.GetFromJsonAsync<JsonElement>($"{path}/{id}", Ct);
        var day = await admin.GetFromJsonAsync<JsonElement>($"{path}?date=2026-10-01", Ct);
        Assert.True(day.GetProperty("enabled").GetBoolean());
        Assert.Equal(failed.GetRawText(), day.GetProperty("job").GetRawText());
        var other = await admin.GetFromJsonAsync<JsonElement>($"{path}?date=2026-09-30", Ct);
        Assert.True(!other.TryGetProperty("job", out var absent) || absent.ValueKind == JsonValueKind.Null);
        Assert.Equal("failed", failed.GetProperty("state").GetString());
        Assert.Equal("delivery_exhausted", failed.GetProperty("failure").GetString());
        var month = await admin.GetFromJsonAsync<JsonElement>($"{path}/month?month=2026-10", Ct);
        var failure = Assert.Single(month.GetProperty("failed").EnumerateArray());
        Assert.Equal(id, failure.GetProperty("id").GetGuid());
        Assert.Equal("2026-10-01", failure.GetProperty("date").GetString());
        Assert.Equal(failed.GetProperty("sourceRevision").GetInt64(), failure.GetProperty("sourceRevision").GetInt64());
        Assert.Equal(8, queue.Attempts);
        queue.Available = true;
        Assert.Equal(HttpStatusCode.Accepted, (await Start(admin, $"{path}/{id}/resume", Guid.NewGuid())).StatusCode);
        var delivery = Assert.Single(queue.Deliveries);
        Assert.True(delivery.Dispatch > 8);
        await using var worker = host.Services.CreateAsyncScope();
        await worker.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(delivery, Ct);
        var completed = await admin.GetFromJsonAsync<JsonElement>($"{path}/{id}", Ct);
        Assert.Equal("completed", completed.GetProperty("state").GetString());
        var refreshed = await admin.GetFromJsonAsync<JsonElement>($"{path}?date=2026-10-01", Ct);
        Assert.Equal(completed.GetRawText(), refreshed.GetProperty("job").GetRawText());
    }

    [Fact]
    public async Task Lost_dispatch_duplicate_delivery_and_retries_produce_one_complete_report()
    {
        await using var app = new FoundationFactory(database.ConnectionString);
        var queue = new TestQueue();
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IReportQueue>(queue)));
        var clerk = $"org_{Guid.NewGuid():N}";
        using var admin = host.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
        var org = await ApiKeyTests.CreateOrganisation(admin);
        var root = $"/v1/organisations/{org}/reports";
        var key = Guid.NewGuid();
        var created = await Start(admin, root + "/jobs", key);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var receipt = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = receipt.GetProperty("id").GetGuid();
        Assert.Equal(1, queue.Attempts);
        var retry = await Start(admin, root + "/jobs", key);
        Assert.Equal(receipt.GetRawText(), (await retry.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(root + "/daily-movements?date=2026-10-01", Ct)).StatusCode);
        queue.Available = true;
        app.Clock.Advance(TimeSpan.FromMinutes(10));
        await using (var recovery = host.Services.CreateAsyncScope())
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().RecoverAsync(Ct);
        var delivery = Assert.Single(queue.Deliveries, d => d.JobId == id);
        await using (var stalled = host.Services.CreateAsyncScope())
        {
            var jobs = stalled.ServiceProvider.GetRequiredService<IReportJobRepository>();
            var claimed = await jobs.ClaimAsync(delivery, app.Clock.GetUtcNow(), Ct);
            Assert.NotNull(claimed);
            app.Clock.Advance(TimeSpan.FromMinutes(4));
            await jobs.ApplyAsync(delivery with { Dispatch = claimed.Dispatch }, new ReportBatch([], null, null),
                app.Clock.GetUtcNow(), Ct);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(root + "/daily-movements?date=2026-10-01", Ct)).StatusCode);
        }
        await using (var recovery = host.Services.CreateAsyncScope())
            await recovery.ServiceProvider.GetRequiredService<ReportJobRunner>().DispatchAsync(org, id, Ct);
        delivery = queue.Deliveries.Last(d => d.JobId == id);
        async Task Process()
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReportJobRunner>().ProcessAsync(delivery, Ct);
        }
        await Task.WhenAll(Process(), Process());
        await Process();
        var status = await admin.GetFromJsonAsync<JsonElement>(root + "/jobs/" + id, Ct);
        Assert.Equal("completed", status.GetProperty("state").GetString());
        var report = await admin.GetFromJsonAsync<JsonElement>(root + "/daily-movements?date=2026-10-01", Ct);
        Assert.Equal(report.GetProperty("id").GetGuid(), status.GetProperty("publicationId").GetGuid());
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.DailyMovementReports.CountAsync(x => x.OrganisationId == org, Ct));
        Assert.Equal(1, await db.ReportJobs.CountAsync(x => x.OrganisationId == org, Ct));
    }

    private static async Task<HttpResponseMessage> Start(HttpClient admin, string path, Guid key, string date = "2026-10-01")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { date })
        };
        request.Headers.Add("Idempotency-Key", key.ToString());
        return await admin.SendAsync(request, Ct);
    }

    private sealed class TestQueue : IReportQueue
    {
        public bool Enabled => true;
        public bool Available { get; set; }
        public int Attempts { get; private set; }
        public List<ReportDelivery> Deliveries { get; } = [];
        public Task EnqueueAsync(ReportDelivery task, CancellationToken ct)
        {
            Attempts++;
            if (!Available) throw new HttpRequestException("queue offline");
            Deliveries.Add(task);
            return Task.CompletedTask;
        }
    }
}
