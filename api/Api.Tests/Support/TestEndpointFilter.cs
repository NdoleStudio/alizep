using Api.Http;
using Api.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Api.Tests.Support;

internal sealed class TestEndpointFilter : IStartupFilter
{
    public const string SensitiveMarker = "private-upstream-secret-never-log";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);
        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet("/_tests/dependency", (Func<Task>)(() =>
                Task.FromException(new DependencyUnavailableException(SensitiveMarker))));
            endpoints.MapGet("/_tests/unexpected", (Func<Task>)(() =>
                Task.FromException(new InvalidOperationException(SensitiveMarker))));
            endpoints.MapGet("/_tests/cancelled", (Func<Task>)(() =>
                Task.FromException(new OperationCanceledException(SensitiveMarker))));
            endpoints.MapGet("/_tests/validation", () =>
                Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required."] }));
            endpoints.MapGet("/_tests/admin", () => Results.Ok()).RequireAuthorization(AuthConstants.ClerkAdmin);
            endpoints.MapGet("/_tests/binding", (int count) => Results.Ok(count));
        });
    };
}
