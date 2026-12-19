namespace Api.Identity;

public sealed class ClerkOptions
{
    public string Issuer { get; set; } = "";
    public string[] AuthorizedParties { get; set; } = [];
    public string BackendSecret { get; set; } = "";
    public string BackendApiUrl { get; set; } = "https://api.clerk.com/v1/";
    public string WebhookSecret { get; set; } = "";

    internal static bool IsBackendApiUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath.EndsWith('/');

    internal static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && string.IsNullOrEmpty(uri.UserInfo)
        && value == uri.GetLeftPart(UriPartial.Authority);

    internal static bool IsHttpsIssuer(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath == "/";
}
