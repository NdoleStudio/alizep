using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Api.Identity;
using Api.Tests.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Api.Tests;

public sealed class ClerkConfigurationTests
{
    [Theory]
    [InlineData("Clerk:Issuer", "http://clerk.alizep.test")]
    [InlineData("Clerk:Issuer", "https://clerk.alizep.test/?query=value")]
    [InlineData("Clerk:Issuer", "")]
    [InlineData("Clerk:Issuer", "https://*.clerk.alizep.test")]
    [InlineData("Clerk:AuthorizedParties:0", "*")]
    [InlineData("Clerk:AuthorizedParties:0", "https://*.alizep.test")]
    [InlineData("Clerk:AuthorizedParties:0", "https://app.alizep.test/path")]
    [InlineData("Clerk:BackendSecret", "")]
    [InlineData("Clerk:WebhookSecret", "")]
    public void Invalid_Clerk_configuration_is_rejected_by_production_options(string key, string value) =>
        ConfigurationValidation.AssertInvalidOptions(key, value);

    [Fact]
    public async Task Invalid_options_reject_real_process_startup_in_parallel()
    {
        // Every attempt is required to pass; these are stress iterations, not retries.
        for (var round = 0; round < 3; round++)
            await Task.WhenAll(
                ConfigurationValidation.AssertStartupRejected("Clerk:AuthorizedParties:0", "https://*.alizep.test",
                    typeof(OptionsValidationException).FullName!,
                    "Clerk:AuthorizedParties must contain exact HTTP(S) frontend origins."),
                ConfigurationValidation.AssertStartupRejected("Clerk:BackendSecret", "",
                    typeof(OptionsValidationException).FullName!, "Clerk:BackendSecret is required."),
                ConfigurationValidation.AssertStartupRejected("Clerk:BackendApiUrl", "http://directory.alizep.test/v1/",
                    typeof(OptionsValidationException).FullName!,
                    "Clerk:BackendApiUrl must be an HTTPS base URL ending in / without credentials, query or fragment."));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://*.alizep.test")]
    [InlineData("https://app.alizep.test/path")]
    [InlineData("")]
    public Task Invalid_Cors_origins_fail_startup(string origin) =>
        ConfigurationValidation.AssertStartupRejected("Cors:Origins:0", origin,
            typeof(InvalidOperationException).FullName!,
            "Cors:Origins must contain exact HTTP(S) frontend origins.");

    [Fact]
    public async Task Production_options_use_only_configured_https_JWKS_and_enable_rotation()
    {
        await using var factory = new FoundationFactory(useStaticJwksConfiguration: false);
        var options = factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Clerk");
        var manager = Assert.IsType<ConfigurationManager<OpenIdConnectConfiguration>>(options.ConfigurationManager);
        Assert.Equal(FoundationFactory.Issuer + "/.well-known/jwks.json", manager.MetadataAddress);
        Assert.True(options.RefreshOnIssuerKeyNotFound);
        Assert.True(manager.AutomaticRefreshInterval > TimeSpan.Zero);
        Assert.True(manager.AutomaticRefreshInterval <= TimeSpan.FromHours(24));
        Assert.Equal(TimeSpan.FromSeconds(5), options.TokenValidationParameters.ClockSkew);
        Assert.False(options.MapInboundClaims);
        Assert.False(options.IncludeErrorDetails);
        Assert.False(options.TokenValidationParameters.ValidateAudience);
        Assert.Equal(["RS256"], options.TokenValidationParameters.ValidAlgorithms);
        Assert.NotNull(options.Events.OnTokenValidated);
    }

    [Fact]
    public async Task Retriever_reads_new_JWKS_keys_and_keeps_configured_issuer()
    {
        using var first = RSA.Create(2048);
        using var second = RSA.Create(2048);
        var documents = new RotatingDocuments(Jwks(first, "first"));
        var retriever = new ClerkJwksRetriever(FoundationFactory.Issuer);
        var address = FoundationFactory.Issuer + "/.well-known/jwks.json";
        var one = await retriever.GetConfigurationAsync(address, documents, TestContext.Current.CancellationToken);
        documents.Json = Jwks(second, "second");
        var two = await retriever.GetConfigurationAsync(address, documents, TestContext.Current.CancellationToken);
        Assert.Equal("first", Assert.Single(one.SigningKeys).KeyId);
        Assert.Equal("second", Assert.Single(two.SigningKeys).KeyId);
        Assert.Equal(FoundationFactory.Issuer, two.Issuer);
        Assert.All(documents.Addresses, actual => Assert.Equal(address, actual));
    }

    [Fact]
    public async Task Unknown_key_refresh_authenticates_rotated_tokens_through_real_JWT_pipeline()
    {
        using var first = RSA.Create(2048);
        using var second = RSA.Create(2048);
        var documents = new RotatingDocuments(Jwks(first, "first"));
        await using var foundation = new FoundationFactory(useStaticJwksConfiguration: false);
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<JwtBearerOptions>("Clerk", options =>
            {
                var production = Assert.IsType<ConfigurationManager<OpenIdConnectConfiguration>>(options.ConfigurationManager);
                options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    production.MetadataAddress!, new ClerkJwksRetriever(FoundationFactory.Issuer), documents)
                {
                    RefreshInterval = TimeSpan.FromSeconds(1)
                };
            })));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer",
            foundation.IssueToken(signingKey: new RsaSecurityKey(first) { KeyId = "first" }));
        using var original = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        documents.Json = Jwks(second, "second");
        client.DefaultRequestHeaders.Authorization = new("Bearer",
            foundation.IssueToken(signingKey: new RsaSecurityKey(second) { KeyId = "second" }));
        HttpStatusCode status = HttpStatusCode.Unauthorized;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            using var rotated = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
            status = rotated.StatusCode;
            if (status == HttpStatusCode.OK)
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(documents.Addresses.Count >= 2);
        Assert.All(documents.Addresses,
            address => Assert.Equal(FoundationFactory.Issuer + "/.well-known/jwks.json", address));
    }

    private static string Jwks(RSA rsa, string id)
    {
        var key = rsa.ExportParameters(false);
        return JsonSerializer.Serialize(new { keys = new[] { new
        {
            kty = "RSA", kid = id, use = "sig", alg = "RS256",
            n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!)
        } } });
    }

    private sealed class RotatingDocuments(string json) : IDocumentRetriever
    {
        public string Json { get; set; } = json;
        public System.Collections.Concurrent.ConcurrentQueue<string> Addresses { get; } = new();
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Addresses.Enqueue(address);
            return Task.FromResult(Json);
        }
    }
}
