using System.Security.Claims;
using Api.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class AuthorizationTests
{
    [Theory]
    [InlineData("Clerk", "admin", null, true, true, true)]
    [InlineData("Clerk", "member", null, true, false, false)]
    [InlineData("Clerk", "owner", null, false, false, false)]
    [InlineData("Clerk", null, null, false, false, false)]
    [InlineData("Clerk", "member", "financial:write", true, false, false)]
    [InlineData("Clerk", null, "financial:read", false, false, false)]
    [InlineData("ApiKey", null, "financial:read", true, false, false)]
    [InlineData("ApiKey", null, "financial:write", false, true, false)]
    [InlineData("ApiKey", "admin", null, false, false, false)]
    [InlineData("untrusted", "admin", "financial:read", false, false, false)]
    [InlineData(null, "admin", "financial:write", false, false, false)]
    public async Task Role_and_scope_permissions_are_identity_bound(
        string? scheme, string? role, string? scope, bool read, bool write, bool admin)
    {
        await using var factory = new FoundationFactory();
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var identity = new ClaimsIdentity(scheme);
        if (role is not null)
            identity.AddClaim(new Claim("alizep:role", role));
        if (scope is not null)
            identity.AddClaim(new Claim("alizep:scope", scope));
        var principal = new ClaimsPrincipal(identity);
        Assert.Equal(read, (await authorization.AuthorizeAsync(principal, null, "FinancialRead")).Succeeded);
        Assert.Equal(write, (await authorization.AuthorizeAsync(principal, null, "FinancialWrite")).Succeeded);
        Assert.Equal(admin, (await authorization.AuthorizeAsync(principal, null, "ClerkAdmin")).Succeeded);
        Assert.Equal(scheme == "Clerk",
            (await authorization.AuthorizeAsync(principal, null, "ClerkUser")).Succeeded);
    }

    [Fact]
    public async Task Claims_on_another_identity_do_not_upgrade_a_Clerk_member()
    {
        await using var factory = new FoundationFactory();
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var principal = new ClaimsPrincipal([
            new ClaimsIdentity([new Claim("alizep:role", "member")], "Clerk"),
            new ClaimsIdentity([new Claim("alizep:role", "admin"), new Claim("alizep:scope", "financial:write")])
        ]);
        Assert.False((await authorization.AuthorizeAsync(principal, null, "FinancialWrite")).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(principal, null, "ClerkAdmin")).Succeeded);
    }
}
