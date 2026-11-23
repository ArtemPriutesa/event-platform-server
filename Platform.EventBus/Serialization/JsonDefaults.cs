using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.EventBus.Serialization;

// Частина 2.2 — Спільні налаштування JSON серіалізації (camelCase)
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}
