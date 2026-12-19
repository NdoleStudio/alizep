using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Data;
using Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class HealthTests
{
    [Fact]
    public async Task Live_does_not_require_authentication_or_a_database()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(
            "/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(
            TestContext.Current.CancellationToken);
        Assert.Equal("ok", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Missing_database_configuration_keeps_liveness_up_and_readiness_unavailable()
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var body = await ready.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("unavailable", body.GetProperty("status").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Fact]
    public async Task Missing_database_configuration_remains_invalid_for_persistence()
    {
        await using var factory = new FoundationFactory();
        using var scope = factory.Services.CreateScope();

        Assert.Throws<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<AlizepDbContext>());
    }
}
