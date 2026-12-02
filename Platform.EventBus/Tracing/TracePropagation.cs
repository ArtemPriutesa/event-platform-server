using System.Diagnostics;
using System.Text;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using RabbitMQ.Client;

namespace Platform.EventBus.Tracing;

// Частина 4.1 — Передача контексту трасування через заголовки W3C traceparent
public static class TracePropagation
{
    public const string ActivitySourceName = "Platform.Messaging";
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    public static void Inject(BasicProperties props)
    {
        var activity = Activity.Current;
        if (activity is null) return;

        props.Headers ??= new Dictionary<string, object?>();

        Propagators.DefaultTextMapPropagator.Inject(
            new PropagationContext(activity.Context, Baggage.Current),
            props.Headers,
            static (headers, key, value) => headers[key] = value);
    }

    public static PropagationContext Extract(IReadOnlyBasicProperties props)
    {
        if (props.Headers is null)
            return default;

        return Propagators.DefaultTextMapPropagator.Extract(
            default,
            props.Headers,
            static (headers, key) =>
            {
                if (TryGetHeaderCaseInsensitive(headers, key, out var val) && val is not null)
                {
                    if (val is byte[] bytes)
                        return [Encoding.UTF8.GetString(bytes)];
                    if (val is string str)
                        return [str];
                    return [val.ToString() ?? string.Empty];
                }
                return [];
            });
    }

    private static bool TryGetHeaderCaseInsensitive(
        IDictionary<string, object?> headers,
        string key,
        out object? value)
    {
        if (headers.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }
}
