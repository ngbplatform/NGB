using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace NGB.Hosting.AspNetCore.ErrorHandling;

public class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IEnumerable<INgbExceptionHttpMapper> exceptionMappers) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var problemDetails = exception.ToProblemDetails(exceptionMappers);

        // Enrich with request-scoped diagnostics.
        problemDetails.Instance = httpContext.Request.Path;
        problemDetails.Extensions["traceId"] = httpContext.TraceIdentifier;

        if (problemDetails.Status == 500)
            logger.LogError("Request failed with status {StatusCode} ({ExceptionType}).", problemDetails.Status, exception.GetType().Name);
        else
            logger.LogWarning("Request failed with status {StatusCode} ({ExceptionType}).", problemDetails.Status, exception.GetType().Name);

        httpContext.Response.StatusCode = problemDetails.Status!.Value;

        await httpContext.Response.WriteAsJsonAsync(
            problemDetails,
            options: (JsonSerializerOptions?)null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);

        return true;
    }
}
