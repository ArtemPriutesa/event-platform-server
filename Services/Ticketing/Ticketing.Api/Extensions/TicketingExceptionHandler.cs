using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Ticketing.Domain.Exceptions;

namespace Ticketing.Api.Extensions;

public sealed class TicketingExceptionHandler(
    ILogger<TicketingExceptionHandler> logger,
    IHostEnvironment environment) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
            return true;
        }

        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        var (status, title, isSafeDomainMessage) = GetProblem(exception);
        if (status >= StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled request failure for {RequestPath}", httpContext.Request.Path);
        }
        else
        {
            logger.LogWarning(
                "Request {RequestPath} failed with {StatusCode}: {ErrorMessage}",
                httpContext.Request.Path,
                status,
                exception.Message);
        }

        httpContext.Response.StatusCode = status;
        var detail = environment.IsDevelopment()
            ? exception.Message
            : status >= StatusCodes.Status500InternalServerError
                ? "The request could not be completed."
                : isSafeDomainMessage
                    ? exception.Message
                    : title;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        await httpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);
        return true;
    }

    private static (int Status, string Title, bool IsSafeDomainMessage) GetProblem(Exception exception)
    {
        if (exception is EntityNotFoundException)
        {
            return (StatusCodes.Status404NotFound, "Resource not found", true);
        }

        if (exception is ConflictException)
        {
            return (StatusCodes.Status409Conflict, "Conflict", true);
        }

        if (exception is ValidationException or FluentValidation.ValidationException)
        {
            return (StatusCodes.Status400BadRequest, "Validation failed", true);
        }

        if (exception is DomainException)
        {
            return (StatusCodes.Status409Conflict, "Conflict", true);
        }

        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation
                        or PostgresErrorCodes.CheckViolation
                        or PostgresErrorCodes.ForeignKeyViolation
                })
            {
                return (StatusCodes.Status409Conflict, "Conflict", false);
            }
        }

        return (StatusCodes.Status500InternalServerError, "An unexpected error occurred", false);
    }
}
