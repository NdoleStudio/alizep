using System.Text.Json;
using Api.Tests.Support;

namespace Api.Tests;

public sealed class OpenApiTests
{
    [Fact]
    public async Task Public_contract_can_be_exported_without_live_clerk_credentials()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.StartsWith("3.0.", root.GetProperty("openapi").GetString());
        var paths = root.GetProperty("paths");
        Assert.Equal(36, paths.EnumerateObject().Count());
        Assert.False(paths.TryGetProperty("/internal/clerk/webhook", out _));
        Assert.All(paths.EnumerateObject(), path => Assert.StartsWith("/v1/", path.Name));
        var names = new HashSet<string>();
        foreach (var path in paths.EnumerateObject())
        foreach (var item in path.Value.EnumerateObject())
        {
            var operation = item.Value;
            var name = operation.GetProperty("operationId").GetString()!;
            Assert.True(names.Add(name));
            var security = operation.GetProperty("security");
            var acceptsApiKey = name is "GetCorrectionJob" or "GetOrganisation" or "GetAccount" or "GetAccountStatement" or "ListAccounts" or "ListRates"
                or "CreateJournalGroup" or "AppendJournal" or "GetJournal" or "GetJournalGroup" or "ListJournalGroups" or "GetDailyMovements"
                or "GetAllTimeOperating" or "GetMonthlyOperating" or "GetWalletOverview" or "GetWalletValuation" or "CorrectJournals" or "GetReportJob" or "GetReportJobDay" or "GetReportMonth";
            Assert.Equal(acceptsApiKey ? 2 : 1, security.GetArrayLength());
            Assert.Single(security[0].EnumerateObject());
            Assert.True(security[0].TryGetProperty("ClerkBearer", out _));
            if (acceptsApiKey)
            {
                Assert.Single(security[1].EnumerateObject());
                Assert.True(security[1].TryGetProperty("ApiKey", out _));
            }
            Assert.True(operation.GetProperty("responses").TryGetProperty("401", out _));
            if (name is "CreateAccount" or "ArchiveAccount" or "RestoreAccount" or "PreviewRate" or "ConfirmRate" or "ConfirmRatePreviewJob" or "QueueRatePreview"
                or "CreateJournalGroup" or "AppendJournal" or "PublishDailyMovements" or "CorrectJournals"
                or "StartReportJob" or "StartReportMonth" or "ResumeReportJob" or "StartCorrectionJob" or "ResumeCorrectionJob"
                or "QueueHistoricalGroup" or "QueueHistoricalAppend")
            {
                var header = Assert.Single(operation.GetProperty("parameters").EnumerateArray(),
                    parameter => parameter.GetProperty("in").GetString() == "header");
                Assert.Equal("Idempotency-Key", header.GetProperty("name").GetString());
                Assert.True(header.GetProperty("required").GetBoolean());
            }
        }
        Assert.Equal(new[] { "AppendJournal", "ArchiveAccount", "ConfirmRate", "ConfirmRatePreviewJob", "CorrectJournals", "CreateAccount", "CreateApiKey",
            "CreateCurrentOrganisation", "CreateJournalGroup", "GetAccount", "GetAccountStatement", "GetAllTimeOperating", "GetCorrectionJob", "GetCurrentOrganisation", "GetDailyMovements", "GetJournal",
            "GetJournalGroup", "GetMe", "GetMonthlyOperating", "GetOrganisation", "GetRatePreviewJob", "GetReportJob", "GetReportJobDay", "GetReportMonth", "GetWalletOverview", "GetWalletValuation", "ListAccounts", "ListApiKeys", "ListAuditEvents", "ListJournalGroups",
            "ListRates", "PreviewRate", "PublishDailyMovements", "QueueHistoricalAppend", "QueueHistoricalGroup", "QueueRatePreview", "RestoreAccount", "ResumeCorrectionJob", "ResumeReportJob", "RevokeApiKey", "StartCorrectionJob", "StartReportJob", "StartReportMonth" },
            names.Order(StringComparer.Ordinal).ToArray());
        var components = root.GetProperty("components");
        var bearer = components.GetProperty("securitySchemes").GetProperty("ClerkBearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        var apiKey = components.GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", apiKey.GetProperty("type").GetString());
        Assert.Equal("header", apiKey.GetProperty("in").GetString());
        Assert.Equal("X-Api-Key", apiKey.GetProperty("name").GetString());
        var schemas = components.GetProperty("schemas");
        foreach (var (name, fields) in new (string, string[])[]
        {
            ("MeResponse", ["clerkUserId", "activeClerkOrganisationId", "role"]),
            ("OrganisationResponse", ["id", "clerkOrganisationId", "baseCurrency", "timeZone"]),
            ("CreateOrganisationRequest", ["baseCurrency", "timeZone"]),
            ("CreateApiKeyRequest", ["name", "scopes"]),
            ("ApiKeySummary", ["id", "name", "scopes", "createdAt", "revokedAt"]),
            ("CreatedApiKeyResponse", ["key", "token"]),
            ("AccountResponse", ["id", "kind", "currency", "archived", "native", "book", "revision"]),
            ("RatePreviewResponse", ["previewId", "revision", "effectiveFrom", "effectiveUntil", "before", "after"]),
            ("RateResponse", ["id", "currency", "effectiveFrom", "rate", "revision"]),
            ("DailyMovementPage", ["date", "timeZone", "baseCurrency", "sourceRevision", "sourceRecordedAt", "publicationRecordedAt",
                "ledgerRevision", "items", "next"]),
            ("DailyMovementItem", ["accountId", "currency", "nativeDebit", "nativeCredit", "nativeNet", "bookDebit", "bookCredit", "bookNet"]),
            ("ProblemDetails", ["type", "title", "status", "detail", "instance", "code", "traceId"]),
            ("HttpValidationProblemDetails", ["code", "traceId", "errors"])
        })
        {
            var properties = schemas.GetProperty(name).GetProperty("properties");
            foreach (var field in fields) Assert.True(properties.TryGetProperty(field, out _), $"{name}.{field}");
        }
        foreach (var name in new[] { "ProblemDetails", "HttpValidationProblemDetails" })
        {
            var schema = schemas.GetProperty(name);
            foreach (var field in new[] { "code", "traceId" })
            {
                Assert.Equal("string", schema.GetProperty("properties").GetProperty(field).GetProperty("type").GetString());
                Assert.Contains(field, schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
            }
        }
        var errors = schemas.GetProperty("HttpValidationProblemDetails").GetProperty("properties")
            .GetProperty("errors").GetProperty("additionalProperties");
        Assert.Equal("array", errors.GetProperty("type").GetString());
        Assert.Equal("string", errors.GetProperty("items").GetProperty("type").GetString());
        Assert.DoesNotContain("secretHash", json, StringComparison.OrdinalIgnoreCase);
        if (Environment.GetEnvironmentVariable("ALIZEP_OPENAPI_OUTPUT") is { Length: > 0 } output)
            await File.WriteAllTextAsync(output, json + "\n", TestContext.Current.CancellationToken);
    }
}
