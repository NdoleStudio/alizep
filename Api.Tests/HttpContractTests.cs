using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;

namespace Api.Tests;

public sealed class HttpContractTests
{
    [Fact]
    public async Task Credential_ambiguity_is_rejected_even_on_preflight()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.ClerkClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/v1/me");
        request.Headers.Add("X-Api-Key", "not-a-secret");
        request.Headers.Add("Origin", FoundationFactory.Origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.BadRequest, "ambiguous_credentials");
    }

    [Theory]
    [InlineData(FoundationFactory.Origin, "GET", "authorization", true)]
    [InlineData(FoundationFactory.Origin, "POST", "content-type,idempotency-key", true)]
    [InlineData(FoundationFactory.Origin, "DELETE", "x-api-key", true)]
    [InlineData("https://evil.test", "GET", "authorization", false)]
    [InlineData(FoundationFactory.Origin + ".evil.test", "GET", "authorization", false)]
    [InlineData(FoundationFactory.Origin, "TRACE", "authorization", false)]
    [InlineData(FoundationFactory.Origin, "GET", "x-unapproved-header", false)]
    public async Task Cors_preflights_have_explicit_allow_lists(string origin, string method, string headers, bool allowed)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/v1/me");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        // A browser permits a preflight only when every requested component is approved.
        var permitted = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins)
            && origins.Contains(origin)
            && response.Headers.TryGetValues("Access-Control-Allow-Methods", out var methods)
            && methods.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)).Contains(method)
            && response.Headers.TryGetValues("Access-Control-Allow-Headers", out var approvedHeaders)
            && headers.Split(',').All(header => approvedHeaders
                .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries))
                .Contains(header, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(allowed, permitted);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Unknown_routes_use_structured_errors()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/v1/does-not-exist", TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Openapi_declares_public_identity_contract_and_bearer_security()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", TestContext.Current.CancellationToken);
        var paths = document.GetProperty("paths");
        Assert.Equal(5, paths.EnumerateObject().Count());
        var operation = paths.GetProperty("/v1/me").GetProperty("get");
        Assert.Equal("GetMe", operation.GetProperty("operationId").GetString());
        Assert.Equal("Identity", operation.GetProperty("tags")[0].GetString());
        Assert.True(operation.GetProperty("responses").TryGetProperty("200", out var success));
        Assert.Contains("MeResponse", success.GetRawText());
        Assert.True(operation.GetProperty("responses").TryGetProperty("401", out _));
        Assert.True(operation.GetProperty("responses").TryGetProperty("400", out _));
        Assert.True(operation.GetProperty("security")[0].TryGetProperty("ClerkBearer", out _));
        var bearer = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("ClerkBearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.False(paths.TryGetProperty("/internal/clerk/webhook", out _));
        foreach (var (path, method, name, codes) in new[]
        {
            ("/v1/organisations/current", "post", "CreateCurrentOrganisation", new[] { "200", "201", "400", "401", "403", "404", "409", "503" }),
            ("/v1/organisations/current", "get", "GetCurrentOrganisation", new[] { "200", "400", "401", "403", "404", "503" }),
            ("/v1/organisations/{organisationId}", "get", "GetOrganisation", new[] { "200", "400", "401", "403", "404", "503" })
        })
        {
            var endpoint = paths.GetProperty(path).GetProperty(method);
            Assert.Equal(name, endpoint.GetProperty("operationId").GetString());
            Assert.Equal("Organisations", endpoint.GetProperty("tags")[0].GetString());
            Assert.True(endpoint.GetProperty("security")[0].TryGetProperty("ClerkBearer", out _));
            foreach (var code in codes)
            {
                var response = endpoint.GetProperty("responses").GetProperty(code);
                Assert.Contains(code.StartsWith('2') ? "OrganisationResponse" : "ProblemDetails", response.GetRawText());
            }
        }
    }

    [Fact]
    public async Task Openapi_documents_key_alternative_only_for_financial_operations_and_typed_management_contracts()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", TestContext.Current.CancellationToken);
        var components = document.GetProperty("components");
        var scheme = components.GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("header", scheme.GetProperty("in").GetString());
        Assert.Equal("X-Api-Key", scheme.GetProperty("name").GetString());
        var paths = document.GetProperty("paths");
        var readSecurity = paths.GetProperty("/v1/organisations/{organisationId}").GetProperty("get").GetProperty("security");
        Assert.Equal(2, readSecurity.GetArrayLength());
        Assert.True(readSecurity[0].TryGetProperty("ClerkBearer", out _));
        Assert.True(readSecurity[1].TryGetProperty("ApiKey", out _));
        foreach (var (path, method, name, schema, success) in new[]
        {
            ("/v1/organisations/{organisationId}/api-keys", "get", "ListApiKeys", "ApiKeySummary", "200"),
            ("/v1/organisations/{organisationId}/api-keys", "post", "CreateApiKey", "CreatedApiKeyResponse", "201"),
            ("/v1/organisations/{organisationId}/api-keys/{keyId}", "delete", "RevokeApiKey", "", "204")
        })
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.Equal(name, operation.GetProperty("operationId").GetString());
            Assert.Equal("ApiKeys", operation.GetProperty("tags")[0].GetString());
            Assert.Equal(1, operation.GetProperty("security").GetArrayLength());
            Assert.True(operation.GetProperty("security")[0].TryGetProperty("ClerkBearer", out _));
            var responses = operation.GetProperty("responses");
            Assert.Contains(schema, responses.GetProperty(success).GetRawText());
            foreach (var code in new[] { "400", "401", "403", "404", "503" })
                Assert.Contains("ProblemDetails", responses.GetProperty(code).GetRawText());
        }
        foreach (var path in new[] { "/v1/me", "/v1/organisations/current" })
            foreach (var operation in paths.GetProperty(path).EnumerateObject())
                Assert.Equal(1, operation.Value.GetProperty("security").GetArrayLength());
        Assert.DoesNotContain("secretHash", components.GetProperty("schemas").GetRawText());
        Assert.Contains("CreateApiKeyRequest", paths.GetProperty("/v1/organisations/{organisationId}/api-keys")
            .GetProperty("post").GetProperty("requestBody").GetRawText());
    }
}
