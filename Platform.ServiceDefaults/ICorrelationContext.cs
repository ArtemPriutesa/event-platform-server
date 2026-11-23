using Microsoft.AspNetCore.Http;

namespace Platform.ServiceDefaults;

public interface ICorrelationContext
{
    string? CorrelationId { get; }
}

public sealed class CorrelationContext(IHttpContextAccessor httpContextAccessor) : ICorrelationContext
{
    public string? CorrelationId =>
        httpContextAccessor.HttpContext?.Request.Headers[CorrelationIdMiddleware.HeaderName].FirstOrDefault()
        ?? httpContextAccessor.HttpContext?.Response.Headers[CorrelationIdMiddleware.HeaderName].FirstOrDefault();
}
