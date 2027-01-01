using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.Tests.Ledger;

[Collection("Postgres")]
public sealed class LedgerWorkloadTests(PostgresFixture database, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task Concurrent_sale_and_history_workload()
    {
        var days = int.Parse(Environment.GetEnvironmentVariable("ALIZEP_BENCHMARK_DAYS") ?? "1");
        Assert.InRange(days, 1, 365);
        await using var app = new FoundationFactory(database.ConnectionString);
        var locks = new LockTimings();
        await using var host = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
            services.ConfigureDbContext<AlizepDbContext>((_, options) => options.AddInterceptors(locks));
        }));
        var writes = new ConcurrentBag<double>();
        var reads = new ConcurrentBag<double>();
        var replays = new ConcurrentBag<double>();
        var chronological = new ConcurrentBag<double>();
        var searches = new ConcurrentBag<double>();
        var first = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        async Task<(Func<Task> Measure, Func<Task> Replay, Func<Task> Browse, Func<Task> Verify)> SeedAsync(HttpClient client)
        {
            var clerk = $"org_{Guid.NewGuid():N}";
            client.DefaultRequestHeaders.Authorization = new("Bearer", app.IssueToken(clerk));
            var org = await ApiKeyTests.CreateOrganisation(client);
            var root = $"/v1/organisations/{org}";
            async Task<JsonElement> Post(string path, object body)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = JsonContent.Create(body) };
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
                request.Headers.Authorization = new("Bearer", app.IssueToken(clerk));
                using var response = await client.SendAsync(request, Ct);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            }
            async Task<Guid> Account(string code, string classification, string? currency = null) =>
                (await Post("/accounts", new { code, name = code, classification, currency,
                    kind = currency is null ? "category" : "wallet" })).GetProperty("id").GetGuid();
            var bank = await Account("BANK", "asset", "XAF");
            var provider = await Account("PROVIDER", "asset", "XAF");
            var income = await Account("SALES", "income");
            var cost = await Account("COST", "expense");
            var fee = await Account("FEES", "expense");
            object[] Sale(DateTimeOffset at) =>
            [
                new { kind = "collection", effectiveAt = at, walletId = bank, categoryId = income,
                    amount = "7210", fees = new[] { new { categoryId = fee, amount = "72" } } },
                new { kind = "expense", effectiveAt = at, walletId = provider, categoryId = cost,
                    amount = "7000", fees = new[] { new { categoryId = fee, amount = "70" } } }
            ];
            for (var day = 0; day < days; day++)
            {
                for (var batch = 0; batch < 40; batch++)
                {
                    var start = first.AddDays(day).AddMinutes(batch);
                    var journals = Enumerable.Range(0, 25).SelectMany(i => Sale(start.AddSeconds(i))).ToArray();
                    await Post("/groups", new { reference = $"history-{day}-{batch}", journals });
                }
            }
            var instant = first.AddDays(days);
            async Task Writer(int lane)
            {
                for (var i = 0; i < 10; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    await Post("/groups", new { reference = $"sample-{lane}-{i}", journals = Sale(instant) });
                    writes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
            async Task Reader()
            {
                for (var i = 0; i < 20; i++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, root + "/accounts/" + bank);
                    request.Headers.Authorization = new("Bearer", app.IssueToken(clerk));
                    var start = Stopwatch.GetTimestamp();
                    using var response = await client.SendAsync(request, Ct);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    reads.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
            async Task Replay()
            {
                var replay = Stopwatch.GetTimestamp();
                await Post("/groups?replay=true", new { reference = "backdated", journals = Sale(instant.AddSeconds(-1)) });
                replays.Add(Stopwatch.GetElapsedTime(replay).TotalMilliseconds);
            }
            async Task Browse()
            {
                foreach (var (filter, samples) in new[] { ("", chronological), ("&search=FEES", searches) })
                {
                    var seen = new HashSet<Guid>();
                    var cursor = "";
                    for (var page = 0; page < 5; page++)
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get,
                            $"{root}/groups?order=newest&limit=10{filter}{cursor}");
                        request.Headers.Authorization = new("Bearer", app.IssueToken(clerk));
                        var started = Stopwatch.GetTimestamp();
                        using var response = await client.SendAsync(request, Ct);
                        samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
                        foreach (var item in result.GetProperty("items").EnumerateArray())
                            Assert.True(seen.Add(item.GetProperty("id").GetGuid()));
                        cursor = $"&revision={result.GetProperty("revision")}&after={result.GetProperty("next")}";
                    }
                    Assert.Equal(50, seen.Count);
                }
            }
            async Task Verify()
            {
                await using var db = database.CreateContext();
                var count = days * 1000 + 21;
                var wallets = await db.LedgerAccounts.Where(x => x.OrganisationId == org && x.Kind == "wallet")
                    .ToDictionaryAsync(x => x.Id, Ct);
                Assert.Equal(count * 7138m, wallets[bank].Native);
                Assert.Equal(count * -7070m, wallets[provider].Native);
                Assert.Equal(count * 2, await db.Journals.CountAsync(x => x.OrganisationId == org, Ct));
            }
            return (() => Task.WhenAll(Writer(1), Writer(2), Reader()), Replay, Browse, Verify);
        }

        var elapsed = Stopwatch.StartNew();
        using var firstClient = host.CreateClient();
        using var secondClient = host.CreateClient();
        var workloads = await Task.WhenAll(SeedAsync(firstClient), SeedAsync(secondClient));
        locks.Samples.Clear();
        var start = Stopwatch.GetTimestamp();
        await Task.WhenAll(workloads.Select(x => x.Measure()));
        var duration = Stopwatch.GetElapsedTime(start);
        var measuredLocks = locks.Samples.ToArray();
        await Task.WhenAll(workloads.Select(x => x.Replay()));
        await Task.WhenAll(workloads.Select(x => x.Browse()));
        await Task.WhenAll(workloads.Select(x => x.Verify()));
        Assert.Equal(40, writes.Count);
        Assert.Equal(40, reads.Count);
        Assert.Equal(40, measuredLocks.Length);
        output.WriteLine($"Two organisations, {days * 1000} historical sales each; elapsed including setup: {elapsed.Elapsed}.");
        output.WriteLine($"Measured sales per second with concurrent reads: {writes.Count / duration.TotalSeconds:F2}");
        foreach (var (label, samples) in new[] { ("post", writes.ToArray()), ("read", reads.ToArray()), ("backdated insert", replays.ToArray()),
            ("chronological group page", chronological.ToArray()), ("account search page", searches.ToArray()),
            ("advisory lock command including round trip", measuredLocks) })
        {
            var sorted = samples.Order().ToArray();
            Assert.NotEmpty(sorted);
            output.WriteLine($"{label}: n={sorted.Length}, p50={sorted[(sorted.Length - 1) / 2]:F2} ms, " +
                $"p95={sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1]:F2} ms, max={sorted[^1]:F2} ms");
        }
    }

    private sealed class LockTimings : DbCommandInterceptor
    {
        public ConcurrentBag<double> Samples { get; } = [];

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
                Samples.Add(eventData.Duration.TotalMilliseconds);
            return ValueTask.FromResult(result);
        }
    }
}
