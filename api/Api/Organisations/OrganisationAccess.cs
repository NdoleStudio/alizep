using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Microsoft.EntityFrameworkCore;

namespace Api.Organisations;

public sealed class OrganisationAccess(AlizepDbContext db, ClerkDirectory directory)
{
    public async Task<Organisation?> FindAsync(Guid id, ClaimsPrincipal actor, CancellationToken ct)
    {
        var organisation = await db.Organisations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (organisation is null || organisation.DisabledAt is not null)
            return null;
        var allowed = actor.Identities.Any(identity => identity.IsAuthenticated
            && (identity.AuthenticationType == AuthConstants.ClerkScheme
                && identity.HasClaim(AuthConstants.ClerkOrganisationClaim, organisation.ClerkOrganisationId)
                || identity.AuthenticationType == AuthConstants.ApiKeyScheme
                && identity.HasClaim(AuthConstants.OrganisationClaim, organisation.Id.ToString())));
        return allowed && await directory.IsActiveAsync(organisation.ClerkOrganisationId, ct)
            ? organisation : null;
    }
}
