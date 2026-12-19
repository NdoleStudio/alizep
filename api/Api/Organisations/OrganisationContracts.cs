namespace Api.Organisations;

public sealed record OrganisationResponse(
    Guid Id, string ClerkOrganisationId, string BaseCurrency, string TimeZone);

public sealed record CreateOrganisationRequest(string BaseCurrency, string TimeZone);
