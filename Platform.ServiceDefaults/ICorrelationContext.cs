using Microsoft.AspNetCore.Http;

namespace Platform.ServiceDefaults;

public interface ICorrelationContext
{
    string? CorrelationId { get; }
}

internal static class CorrelationIdAmbient
{
    private static readonly AsyncLocal<string?> CurrentId = new();

    public static string? Value
    {
        get => CurrentId.Value;
        set => CurrentId.Value = value;
    }
}

public sealed class CorrelationContext(IHttpContextAccessor httpContextAccessor) : ICorrelationContext
{
    public string? CorrelationId =>
        CorrelationIdAmbient.Value
        ?? httpContextAccessor.HttpContext?.Request.Headers[CorrelationIdMiddleware.HeaderName].FirstOrDefault()
        ?? httpContextAccessor.HttpContext?.Response.Headers[CorrelationIdMiddleware.HeaderName].FirstOrDefault();
}
