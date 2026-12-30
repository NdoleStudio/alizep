using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Api.Organisations;
using Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

[Collection("Postgres")]
public sealed class OrganisationAccessTests(PostgresFixture database)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Clerk", "alizep:clerk-org", true)]
    [InlineData("ApiKey", "alizep:organisation", true)]
    [InlineData("ApiKey", "alizep:clerk-org", false)]
    [InlineData("Clerk", "alizep:organisation", false)]
    [InlineData("untrusted", "alizep:clerk-org", false)]
    [InlineData(null, "alizep:clerk-org", false)]
    public async Task Access_requires_mapping_on_the_correct_authenticated_identity(string? scheme, string claim, bool allowed)
    {
        var organisation = new Organisation
        {
            ClerkOrganisationId = $"org_{Guid.NewGuid():N}", BaseCurrency = "XAF", TimeZone = "UTC",
            CreatedAt = DateTimeOffset.UtcNow
        };
        await using (var db = database.CreateContext())
        {
            db.Organisations.Add(organisation);
            await db.SaveChangesAsync(Ct);
        }
        await using var factory = new FoundationFactory(database.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(claim, claim == AuthConstants.OrganisationClaim ? organisation.Id.ToString() : organisation.ClerkOrganisationId)], scheme));
        var result = await scope.ServiceProvider.GetRequiredService<OrganisationAccess>().FindAsync(organisation.Id, principal, Ct);
        Assert.Equal(allowed, result is not null);
        if (!allowed)
            Assert.Empty(factory.Directory.Calls);
    }

    [Fact]
    public async Task Disabled_organisations_never_query_Clerk()
    {
        var organisation = new Organisation
        {
            ClerkOrganisationId = $"org_{Guid.NewGuid():N}", BaseCurrency = "XAF", TimeZone = "UTC",
            CreatedAt = DateTimeOffset.UtcNow, DisabledAt = DateTimeOffset.UtcNow
        };
        await using (var db = database.CreateContext())
        {
            db.Organisations.Add(organisation);
            await db.SaveChangesAsync(Ct);
        }
        await using var factory = new FoundationFactory(database.ConnectionString);
        factory.Directory.Outage = true;
        await using var scope = factory.Services.CreateAsyncScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthConstants.OrganisationClaim, organisation.Id.ToString())], AuthConstants.ApiKeyScheme));
        Assert.Null(await scope.ServiceProvider.GetRequiredService<OrganisationAccess>().FindAsync(organisation.Id, principal, Ct));
        Assert.Empty(factory.Directory.Calls);
    }
}
