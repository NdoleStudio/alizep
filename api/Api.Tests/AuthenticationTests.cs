using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Tests.Support;
using Microsoft.IdentityModel.Tokens;

namespace Api.Tests;

public sealed class AuthenticationTests
{
    public static IEnumerable<object[]> DuplicateClaims()
    {
        foreach (var name in new[] { "iss", "sub", "v", "azp", "iat", "nbf", "exp", "o", "o.id", "o.rol" })
            foreach (var reverse in new[] { false, true })
                yield return new object[] { name, reverse };
    }

    [Fact]
    public async Task Raw_JSON_signer_authenticates_a_valid_session()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.SignRawPayload(RawPayload()));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/me", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [MemberData(nameof(DuplicateClaims))]
    public async Task Signed_duplicate_JSON_claims_are_unauthenticated(string claim, bool reverse)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        var raw = RawPayload(claim, reverse);
        using var document = JsonDocument.Parse(raw);
        var target = claim.StartsWith("o.", StringComparison.Ordinal)
            ? document.RootElement.GetProperty("o") : document.RootElement;
        Assert.Equal(2, target.EnumerateObject().Count(p => p.Name == claim.Split('.')[^1]));
        var token = factory.SignRawPayload(raw);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.DoesNotContain(token, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static string RawPayload(string? duplicate = null, bool reverse = false)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string Property(string name, string first, string second, string? path = null)
        {
            var key = JsonSerializer.Serialize(name) + ":";
            if (duplicate != (path ?? name))
                return key + first;
            return reverse ? key + second + "," + key + first : key + first + "," + key + second;
        }
        var organisation = "{" + Property("id", "\"org_foundation\"", "\"org_other\"", "o.id")
            + "," + Property("rol", "\"member\"", "\"admin\"", "o.rol") + "}";
        return "{" + string.Join(",", new[]
        {
            Property("iss", JsonSerializer.Serialize(FoundationFactory.Issuer), "\"https://other.alizep.test\""),
            Property("sub", "\"user_foundation\"", "\"user_other\""),
            Property("v", "2", "1"),
            Property("azp", JsonSerializer.Serialize(FoundationFactory.Origin), "\"https://other.alizep.test\""),
            Property("iat", (now - 2).ToString(), (now - 1).ToString()),
            Property("nbf", (now - 2).ToString(), (now - 1).ToString()),
            Property("exp", (now + 55).ToString(), (now + 54).ToString()),
            Property("o", organisation, """{"id":"org_other","rol":"admin"}""")
        }) + "}";
    }

    [Theory]
    [InlineData(null, "admin", null)]
    [InlineData("org_foundation", "admin", "admin")]
    [InlineData("org_foundation", "member", "member")]
    [InlineData("org_foundation", "owner", null)]
    [InlineData("org_foundation", "Admin", null)]
    public async Task Valid_sessions_return_only_public_identity(string? org, string role, string? expectedRole)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.ClerkClient(org, role);
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("user_foundation", body.GetProperty("clerkUserId").GetString());
        Assert.Equal(org, body.GetProperty("activeClerkOrganisationId").GetString());
        Assert.Equal(expectedRole, body.GetProperty("role").GetString());
        Assert.Equal(3, body.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("https://wrong-issuer.test", FoundationFactory.Origin, 60)]
    [InlineData(FoundationFactory.Issuer, "https://wrong-origin.test", 60)]
    [InlineData(FoundationFactory.Issuer, FoundationFactory.Origin + "/", 60)]
    [InlineData(FoundationFactory.Issuer, FoundationFactory.Origin, 61)]
    [InlineData(FoundationFactory.Issuer, FoundationFactory.Origin, 600)]
    [InlineData(FoundationFactory.Issuer, FoundationFactory.Origin, -60)]
    public async Task Invalid_tokens_are_rejected(string issuer, string origin, int seconds)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer",
            factory.IssueToken(issuer: issuer, origin: origin, lifetimeSeconds: seconds));
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Theory]
    [InlineData("missing-azp")]
    [InlineData("missing-iat")]
    [InlineData("missing-nbf")]
    [InlineData("missing-exp")]
    [InlineData("missing-sub")]
    [InlineData("missing-v")]
    [InlineData("version-one")]
    [InlineData("empty-sub")]
    [InlineData("future-iat")]
    [InlineData("future-nbf")]
    [InlineData("string-iat")]
    [InlineData("fractional-iat")]
    [InlineData("string-exp")]
    [InlineData("string-nbf")]
    [InlineData("string-version")]
    [InlineData("array-azp")]
    [InlineData("array-sub")]
    [InlineData("expired")]
    [InlineData("malformed-org")]
    [InlineData("null-org")]
    [InlineData("empty-org")]
    [InlineData("missing-role")]
    [InlineData("numeric-role")]
    [InlineData("reserved-role")]
    [InlineData("reserved-scope")]
    [InlineData("reserved-other")]
    [InlineData("wrong-signature")]
    [InlineData("wrong-algorithm")]
    public async Task Invalid_claims_and_signatures_fail_closed(string failure)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        var token = factory.IssueToken("org_foundation", "member", mutate: payload =>
        {
            if (failure.StartsWith("missing-", StringComparison.Ordinal) && failure != "missing-role")
                payload.Remove(failure["missing-".Length..]);
            switch (failure)
            {
                case "version-one": payload["v"] = 1; break;
                case "empty-sub": payload["sub"] = " "; break;
                case "future-iat": payload["iat"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds(); break;
                case "future-nbf": payload["nbf"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds(); break;
                case "string-iat": payload["iat"] = payload["iat"].ToString(); break;
                case "fractional-iat": payload["iat"] = 1.5; break;
                case "string-exp": payload["exp"] = payload["exp"].ToString(); break;
                case "string-nbf": payload["nbf"] = payload["nbf"].ToString(); break;
                case "string-version": payload["v"] = "2"; break;
                case "array-azp": payload["azp"] = new[] { FoundationFactory.Origin }; break;
                case "array-sub": payload["sub"] = new[] { "user_foundation" }; break;
                case "expired":
                    var expired = DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds();
                    payload["iat"] = expired - 60; payload["nbf"] = expired - 60; payload["exp"] = expired;
                    break;
                case "malformed-org": payload["o"] = "{not-json"; break;
                case "null-org": payload["o"] = null!; break;
                case "empty-org": payload["o"] = new Dictionary<string, object> { ["id"] = "", ["rol"] = "admin" }; break;
                case "missing-role": payload["o"] = new Dictionary<string, object> { ["id"] = "org_foundation" }; break;
                case "numeric-role": payload["o"] = new Dictionary<string, object> { ["id"] = "org_foundation", ["rol"] = 2 }; break;
                case "reserved-role": payload["alizep:role"] = "admin"; break;
                case "reserved-scope": payload["alizep:scope"] = "financial:write"; break;
                case "reserved-other": payload["alizep:anything"] = "injected"; break;
            }
        }, algorithm: failure == "wrong-algorithm" ? SecurityAlgorithms.RsaSha512 : SecurityAlgorithms.RsaSha256,
            wrongKey: failure == "wrong-signature");
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.DoesNotContain(token, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer not-a-token")]
    [InlineData("Basic abc")]
    [InlineData("Bearer")]
    public async Task Missing_or_malformed_credentials_are_unauthenticated(string? authorization)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        if (authorization is not null)
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
    }

    [Theory]
    [InlineData("both")]
    [InlineData("authorization-values")]
    [InlineData("key-values")]
    [InlineData("authorization-comma")]
    [InlineData("key-comma")]
    public async Task Ambiguous_credentials_are_bad_requests(string variant)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        switch (variant)
        {
            case "both":
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + factory.IssueToken());
                request.Headers.TryAddWithoutValidation("X-Api-Key", "not-a-secret"); break;
            case "authorization-values":
                request.Headers.TryAddWithoutValidation("Authorization", new[] { "Bearer one", "Bearer two" }); break;
            case "key-values":
                request.Headers.TryAddWithoutValidation("X-Api-Key", new[] { "one", "two" }); break;
            case "authorization-comma":
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer one, Bearer two"); break;
            case "key-comma":
                request.Headers.TryAddWithoutValidation("X-Api-Key", "one,two"); break;
        }
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.BadRequest, "ambiguous_credentials");
    }

    [Fact]
    public async Task Api_key_alone_cannot_authenticate_as_a_Clerk_user()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "not-a-secret");
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    [Fact]
    public async Task Recently_expired_session_within_skew_is_accepted()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        // Start the host before issuing the short-lived token.
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.IssueToken(mutate: payload =>
        {
            var expired = DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds();
            payload["iat"] = expired - 60; payload["nbf"] = expired - 60; payload["exp"] = expired;
        }));
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    internal static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonSerializer.Deserialize<JsonElement>(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
    }
}
