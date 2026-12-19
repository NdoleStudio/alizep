namespace Api.ApiKeys;

public sealed record CreateApiKeyRequest(string Name, string[] Scopes)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 100)
            errors["name"] = ["Use a name of 1 to 100 characters."];
        if (Scopes is null || Scopes.Length is < 1 or > 2
            || Scopes.Any(scope => scope is not ("financial:read" or "financial:write"))
            || Scopes.Distinct(StringComparer.Ordinal).Count() != Scopes.Length)
            errors["scopes"] = ["Use a nonempty, distinct subset of financial:read and financial:write."];
        return errors;
    }
}

public sealed record ApiKeySummary(
    Guid Id, string Name, string[] Scopes, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt);

public sealed record CreatedApiKeyResponse(ApiKeySummary Key, string Token);
