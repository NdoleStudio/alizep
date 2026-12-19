namespace Api.Identity;

public static class AuthConstants
{
    public const string DefaultScheme = "Alizep";
    public const string ClerkScheme = "Clerk";
    public const string ApiKeyScheme = "ApiKey";
    public const string ClerkUser = "ClerkUser";
    public const string ClerkAdmin = "ClerkAdmin";
    public const string FinancialRead = "FinancialRead";
    public const string FinancialWrite = "FinancialWrite";
    public const string ClerkOrganisationClaim = "alizep:clerk-org";
    public const string RoleClaim = "alizep:role";
    public const string ScopeClaim = "alizep:scope";
    public const string OrganisationClaim = "alizep:organisation";
    public const string KeyIdClaim = "alizep:key-id";
}
