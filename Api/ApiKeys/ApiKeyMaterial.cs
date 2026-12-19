using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Api.ApiKeys;

public static class ApiKeyMaterial
{
    public static (string Token, byte[] Hash) Create(Guid id)
    {
        var secret = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var token = $"alizep_{id:N}.{secret}";
        return (token, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public static bool TryReadId(string token, out Guid id)
    {
        id = default;
        if (token is null || token.Length != 83 || !token.StartsWith("alizep_", StringComparison.Ordinal)
            || token[39] != '.' || !Guid.TryParseExact(token.AsSpan(7, 32), "N", out var parsed))
            return false;
        var secret = token[40..];
        if (secret.Any(c => !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            return false;
        // Reject noncanonical trailing bits rather than accepting aliases of the secret.
        byte[] bytes;
        try { bytes = Base64UrlEncoder.DecodeBytes(secret); }
        catch (FormatException) { return false; }
        if (bytes.Length != 32 || Base64UrlEncoder.Encode(bytes) != secret)
            return false;
        id = parsed;
        return true;
    }
}
