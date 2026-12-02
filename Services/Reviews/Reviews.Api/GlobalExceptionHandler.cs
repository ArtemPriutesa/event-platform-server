using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using Reviews.Domain.Exceptions;

namespace Reviews.Api;

public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IHostEnvironment environment) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
            return true;
        }

        if (context.Response.HasStarted)
        {
            return false;
        }

        var (status, title) = exception switch
        {
            ValidationException => (StatusCodes.Status400BadRequest, "Request validation failed"),
            DomainException => (StatusCodes.Status400BadRequest, "Domain rule violated"),
            ForbiddenException => (StatusCodes.Status403Forbidden, "Forbidden"),
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ConflictException => (StatusCodes.Status409Conflict, "Resource conflict"),
            MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
                => (StatusCodes.Status409Conflict, "Duplicate resource"),
            MongoConnectionException => (StatusCodes.Status503ServiceUnavailable, "Database unavailable"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected server error")
        };

        logger.Log(status >= 500 ? LogLevel.Error : LogLevel.Information, exception,
            "Request failed with HTTP {StatusCode}", status);
        context.Response.StatusCode = status;
        if (exception is ValidationException validation)
        {
            var errors = validation.Errors.GroupBy(x => x.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(x => x.ErrorMessage).ToArray());
            await context.Response.WriteAsJsonAsync(new ValidationProblemDetails(errors)
            {
                Status = status,
                Title = title,
                Instance = context.Request.Path
            }, options: null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        }
        else
        {
            var detail = exception is MongoWriteException
                ? (environment.IsDevelopment() ? exception.Message : "A conflicting resource already exists.")
                : status < 500
                    ? exception.Message
                    : null;

            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Instance = context.Request.Path
            }, options: null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        }
        return true;
    }
}
