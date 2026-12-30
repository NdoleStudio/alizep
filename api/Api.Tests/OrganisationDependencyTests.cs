using System.Net;
using Api.Tests.Support;

namespace Api.Tests;

public sealed class OrganisationDependencyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Database_outage_fails_organisation_and_webhook_requests_explicitly_but_not_me()
    {
        await using var factory = new FoundationFactory(
            "Host=127.0.0.1;Port=1;Database=absent;Username=absent;Password=absent;Timeout=1");
        using var admin = factory.ClerkClient("org_database_outage");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/v1/me", Ct)).StatusCode);
        foreach (var response in new[]
        {
            await OrganisationTests.Create(admin),
            await admin.GetAsync("/v1/organisations/current", Ct),
            await admin.GetAsync($"/v1/organisations/{Guid.NewGuid()}", Ct),
            await ClerkWebhookTests.Send(admin, factory, ClerkWebhookTests.Delete("org_database_outage"))
        })
            await AuthenticationTests.AssertProblem(response, HttpStatusCode.ServiceUnavailable, "dependency_unavailable");
    }

    [Theory]
    [InlineData("http://api.clerk.com/v1/")]
    [InlineData("https://user:password@api.clerk.com/v1/")]
    [InlineData("https://api.clerk.com/v1/?query=1")]
    [InlineData("https://api.clerk.com/v1/#fragment")]
    [InlineData("https://api.clerk.com/v1")]
    public void Unsafe_backend_configuration_is_rejected_by_production_options(string url) =>
        ConfigurationValidation.AssertInvalidOptions("Clerk:BackendApiUrl", url);
}
