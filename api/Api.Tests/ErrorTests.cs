using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Http;
using Api.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.Tests;

public sealed class ErrorTests
{
    [Theory]
    [InlineData("dependency", HttpStatusCode.ServiceUnavailable, "dependency_unavailable")]
    [InlineData("unexpected", HttpStatusCode.InternalServerError, "internal_error")]
    [InlineData("cancelled", HttpStatusCode.InternalServerError, "internal_error")]
    [InlineData("binding?count=not-an-int", HttpStatusCode.BadRequest, "invalid_request")]
    public async Task Exceptions_are_structured_and_do_not_leak_secrets(string endpoint, HttpStatusCode status, string code)
    {
        using var logs = new CapturedLogs();
        await using var foundation = new FoundationFactory();
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter, TestEndpointFilter>();
            services.AddSingleton<ILoggerProvider>(logs);
        }));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/_tests/" + endpoint, TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, status, code);
        Assert.DoesNotContain(TestEndpointFilter.SensitiveMarker,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(TestEndpointFilter.SensitiveMarker));
        if ((int)status >= 500)
            Assert.Contains(logs.Messages, message => message.Contains(code));
    }

    [Fact]
    public async Task Validation_errors_keep_fields_and_common_extensions()
    {
        await using var foundation = new FoundationFactory();
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter, TestEndpointFilter>()));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/_tests/validation", TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Name is required.", body.GetProperty("errors").GetProperty("name")[0].GetString());
    }

    [Fact]
    public async Task Clerk_member_receives_structured_forbidden_response()
    {
        await using var foundation = new FoundationFactory();
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter, TestEndpointFilter>()));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", foundation.IssueToken("org_foundation", "member"));
        using var response = await client.GetAsync("/_tests/admin", TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Aborted_requests_are_not_converted_to_success()
    {
        using var logs = new CapturedLogs();
        using var loggerFactory = new LoggerFactory([logs]);
        var handler = new ApiExceptionHandler(loggerFactory.CreateLogger<ApiExceptionHandler>());
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = source.Token };
        Assert.False(await handler.TryHandleAsync(context, new OperationCanceledException(source.Token), source.Token));
        Assert.False(context.Response.HasStarted);
        Assert.Empty(logs.Messages);
    }

    [Fact]
    public async Task Empty_credential_headers_are_still_ambiguous()
    {
        await using var factory = new FoundationFactory();
        var response = await factory.Server.SendAsync(context =>
        {
            context.Request.Method = "GET";
            context.Request.Path = "/v1/me";
            context.Request.Headers.Authorization = "";
            context.Request.Headers["X-Api-Key"] = "";
        }, TestContext.Current.CancellationToken);
        Assert.Equal(400, response.Response.StatusCode);
    }

    [Theory]
    [InlineData("/v1/me", HttpStatusCode.Unauthorized, "unauthenticated")]
    [InlineData("/v1/missing", HttpStatusCode.NotFound, "not_found")]
    public async Task Errors_remain_structured_for_non_JSON_accept_headers(string path, HttpStatusCode status, string code)
    {
        await using var factory = new FoundationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, status, code);
    }

    [Fact]
    public async Task Authentication_failures_do_not_log_token_or_untrusted_claim_values()
    {
        using var logs = new CapturedLogs();
        await using var foundation = new FoundationFactory();
        await using var factory = foundation.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ILoggerProvider>(logs)));
        using var client = factory.CreateClient();
        var token = foundation.IssueToken(issuer: TestEndpointFilter.SensitiveMarker);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var response = await client.GetAsync("/v1/me", TestContext.Current.CancellationToken);
        await AuthenticationTests.AssertProblem(response, HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.DoesNotContain(logs.Messages, message => message.Contains(token)
            || message.Contains(TestEndpointFilter.SensitiveMarker)
            || message.Contains(foundation.WebhookSecret));
    }
}
