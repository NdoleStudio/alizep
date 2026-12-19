using System.Net;
using System.Security.Cryptography;
using System.Text;
using Api.ApiKeys;
using Api.Tests.Support;

namespace Api.Tests;

public sealed class ApiKeyMaterialTests
{
    [Fact]
    public void Generated_keys_have_independent_256_bit_secrets_even_for_the_same_ID()
    {
        var id = Guid.CreateVersion7();
        var first = ApiKeyMaterial.Create(id);
        var second = ApiKeyMaterial.Create(id);
        Assert.StartsWith($"alizep_{id:N}.", first.Token);
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(32, first.Hash.Length);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(first.Token)), first.Hash);
        Assert.True(ApiKeyMaterial.TryReadId(first.Token, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ALIZEP_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("alizep_00000000-0000-0000-0000-000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("alizep_0000000000000000000000000000000z.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("alizep_00000000000000000000000000000001+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA.")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ")]
    [InlineData("alizep_00000000000000000000000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAé")]
    public void Parser_rejects_malformed_and_noncanonical_tokens(string? token)
    {
        Assert.False(ApiKeyMaterial.TryReadId(token!, out var id));
        Assert.Equal(Guid.Empty, id);
    }

    [Fact]
    public async Task Malformed_key_does_not_query_database_but_well_formed_key_preserves_outage_status()
    {
        await using var factory = new FoundationFactory(
            "Host=127.0.0.1;Port=1;Database=absent;Username=absent;Timeout=1");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", "malformed");
        await AuthenticationTests.AssertProblem(
            await client.GetAsync($"/v1/organisations/{Guid.NewGuid()}", TestContext.Current.CancellationToken),
            HttpStatusCode.Unauthorized, "unauthenticated");
        client.DefaultRequestHeaders.Remove("X-Api-Key");
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKeyMaterial.Create(Guid.NewGuid()).Token);
        await AuthenticationTests.AssertProblem(
            await client.GetAsync($"/v1/organisations/{Guid.NewGuid()}", TestContext.Current.CancellationToken),
            HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
    }
}
