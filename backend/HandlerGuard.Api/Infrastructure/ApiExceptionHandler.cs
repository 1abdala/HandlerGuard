using HandlerGuard.Core.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace HandlerGuard.Api.Infrastructure;

/// <summary>Maps domain exceptions to RFC 7807 problem responses; everything else becomes a logged 500.</summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ApiExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public ApiExceptionHandler(ILogger<ApiExceptionHandler> logger, IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title, code) = exception switch
        {
            NotFoundException e => (StatusCodes.Status404NotFound, "Not found", e.Code),
            ConflictException e => (StatusCodes.Status409Conflict, "Conflict", e.Code),
            ValidationException e => (StatusCodes.Status400BadRequest, "Validation failed", e.Code),
            DomainException e => (StatusCodes.Status400BadRequest, "Request rejected", e.Code),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Malformed request", "bad_request"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected server error", "internal_error"),
        };

        if (status >= 500)
        {
            _logger.LogError(exception, "Unhandled exception on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            _logger.LogInformation("Request rejected ({Code}): {Message}", code, exception.Message);
        }

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            // Internal details are only exposed outside production (development and automated tests).
            Detail = status >= 500
                ? (_environment.IsProduction() ? "An internal error occurred. See server logs." : exception.ToString())
                : exception.Message,
        };
        problem.Extensions["code"] = code;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
