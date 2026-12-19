using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Http;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            return false;

        var (status, title, code) = exception switch
        {
            DependencyUnavailableException => (503, "Dependency unavailable", "dependency_unavailable"),
            _ when DatabaseUnavailable(exception) => (503, "Dependency unavailable", "dependency_unavailable"),
            BadHttpRequestException badRequest => (badRequest.StatusCode, "Invalid request", "invalid_request"),
            _ => (500, "An unexpected error occurred", "internal_error")
        };
        // Exception messages can contain upstream credentials or request bodies.
        logger.LogError("Request failed with {Code}; exception type {ExceptionType}; trace {TraceId}.",
            code, exception.GetType().Name, context.TraceIdentifier);
        await Results.Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context);
        return true;
    }

    private static bool DatabaseUnavailable(Exception exception) => exception switch
    {
        NpgsqlException { IsTransient: true } => true,
        DbUpdateException or InvalidOperationException when exception.InnerException is not null =>
            DatabaseUnavailable(exception.InnerException),
        _ => false
    };

    public static void CustomizeProblemDetails(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        problem.Extensions.TryAdd("code", problem switch
        {
            HttpValidationProblemDetails => "validation_failed",
            { Status: 400 } => "invalid_request",
            { Status: 401 } => "unauthenticated",
            { Status: 403 } => "forbidden",
            { Status: 404 } => "not_found",
            { Status: 405 } => "method_not_allowed",
            { Status: 503 } => "dependency_unavailable",
            { Status: >= 500 } => "internal_error",
            _ => "request_failed"
        });
        problem.Extensions.TryAdd("traceId", context.HttpContext.TraceIdentifier);
    }
}
