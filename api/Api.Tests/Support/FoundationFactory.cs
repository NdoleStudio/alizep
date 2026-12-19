using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Api.Tests.Support;

public sealed class FoundationFactory(string? connectionString = null, bool useStaticJwksConfiguration = true)
    : WebApplicationFactory<Program>
{
    private readonly RSA rsa = RSA.Create(2048);
    public const string Issuer = "https://clerk.alizep.test";
    public const string Origin = "https://app.alizep.test";
    public ClerkDirectoryTransport Directory { get; } = new();
    public MutableTimeProvider Clock { get; } = new();
    public string WebhookSecret { get; } =
        "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public string IssueToken(string? orgId = null, string role = "admin",
        string issuer = Issuer, string origin = Origin, int lifetimeSeconds = 60,
        Action<JwtPayload>? mutate = null, string algorithm = SecurityAlgorithms.RsaSha256,
        bool wrongKey = false, SecurityKey? signingKey = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new JwtPayload
        {
            ["iss"] = issuer, ["sub"] = "user_foundation", ["v"] = 2,
            ["azp"] = origin, ["iat"] = now, ["nbf"] = now, ["exp"] = now + lifetimeSeconds
        };
        if (orgId is not null)
            payload["o"] = new Dictionary<string, object> { ["id"] = orgId, ["rol"] = role };
        mutate?.Invoke(payload);
        using var otherRsa = wrongKey ? RSA.Create(2048) : null;
        var key = signingKey ?? new RsaSecurityKey(otherRsa ?? rsa) { KeyId = "foundation" };
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            new JwtHeader(new SigningCredentials(key, algorithm)), payload));
    }

    public HttpClient ClerkClient(string? orgId = null, string role = "admin")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", IssueToken(orgId, role));
        return client;
    }

    public string SignRawPayload(string json)
    {
        var header = Base64UrlEncoder.Encode("""{"alg":"RS256","typ":"JWT","kid":"foundation"}""");
        var input = header + "." + Base64UrlEncoder.Encode(json);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return input + "." + Base64UrlEncoder.Encode(signature);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = connectionString,
                ["Cors:Origins:0"] = Origin,
                ["Clerk:Issuer"] = Issuer,
                ["Clerk:AuthorizedParties:0"] = Origin,
                ["Clerk:BackendSecret"] = "sk_test_foundation_not_a_credential",
                ["Clerk:BackendApiUrl"] = "https://directory.alizep.test/v1/",
                ["Clerk:WebhookSecret"] = WebhookSecret
            }));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddHttpClient("ClerkDirectory")
                .ConfigurePrimaryHttpMessageHandler(() => Directory);
        });
        if (useStaticJwksConfiguration)
            builder.ConfigureTestServices(services =>
                services.PostConfigure<JwtBearerOptions>("Clerk", options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    configuration.SigningKeys.Add(
                        new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "foundation" });
                    options.ConfigurationManager =
                        new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            rsa.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        rsa.Dispose();
    }
}
