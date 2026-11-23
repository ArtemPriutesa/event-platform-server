using System.Text.Json;
using Microsoft.Extensions.Logging;
using Platform.EventBus.Abstractions;
using Platform.EventBus.Events;
using Platform.EventBus.Serialization;
using Platform.EventBus.Tracing;
using RabbitMQ.Client;

namespace Platform.EventBus.Publishing;

// Частина 2.2 — Публікатор подій через RabbitMQ 7.x
public sealed class RabbitMqEventPublisher(
    IConnection connection,
    ILogger<RabbitMqEventPublisher> logger) : IEventPublisher
{
    public async Task PublishAsync<T>(T @event, string exchange, string routingKey, CancellationToken ct = default)
        where T : IntegrationEvent
    {
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);

        var props = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = @event.EventId.ToString(),
            Type = typeof(T).Name,
            Headers = new Dictionary<string, object?>
            {
                ["x-correlation-id"] = @event.CorrelationId,
                ["x-schema-version"] = 1
            }
        };

        TracePropagation.Inject(props);

        var body = JsonSerializer.SerializeToUtf8Bytes(@event, JsonDefaults.Options);

        await channel.BasicPublishAsync(
            exchange: exchange,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);

        logger.LogInformation(
            "Published {EventType} {EventId} {CorrelationId} to {Exchange}/{RoutingKey}",
            typeof(T).Name,
            @event.EventId,
            @event.CorrelationId,
            exchange,
            routingKey);
    }
}
