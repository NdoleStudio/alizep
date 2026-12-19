namespace Api.Http;

public sealed class CredentialHeadersMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Request.Headers;
        if ((headers.ContainsKey("Authorization") && headers.ContainsKey("X-Api-Key"))
            || MultipleValues(headers, "Authorization") || MultipleValues(headers, "X-Api-Key"))
        {
            await Results.Problem(statusCode: 400, title: "Ambiguous credentials",
                extensions: new Dictionary<string, object?> { ["code"] = "ambiguous_credentials" })
                .ExecuteAsync(context);
            return;
        }
        await next(context);
    }

    private static bool MultipleValues(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out var values)
        && (values.Count > 1 || values.Any(value => value?.Contains(',') == true));
}
