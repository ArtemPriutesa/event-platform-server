using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Platform.EventBus.Events;
using Platform.EventBus.Serialization;
using Platform.EventBus.Topology;
using Platform.EventBus.Tracing;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Reviews.Application.Abstractions;

namespace Reviews.Infrastructure.Messaging;

// Частина 3.1 — Consumer як BackgroundService з ручним підтвердженням для сервісу Reviews
public class CatalogEventsConsumer(
    IConnection connection,
    IServiceScopeFactory scopes,
    ILogger<CatalogEventsConsumer> logger) : BackgroundService
{
    private const int MaxRetries = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        // Частина 1.3 — Оголошення топології на старті споживача
        await Topology.DeclareTopologyAsync(channel, stoppingToken);

        // Частина 3.1 — BasicQos (prefetch 10)
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) => await OnMessageAsync(channel, ea, stoppingToken);

        // Частина 3.1 — BasicConsumeAsync з autoAck: false
        await channel.BasicConsumeAsync(
            queue: Topology.ReviewsQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Reviews CatalogEventsConsumer started listening on {Queue}", Topology.ReviewsQueue);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Reviews CatalogEventsConsumer stopping on {Queue}", Topology.ReviewsQueue);
        }
    }

    private async Task OnMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        // Частина 4.2 — Відновлення контексту трасування W3C із заголовків
        var propContext = TracePropagation.Extract(ea.BasicProperties);
        using var activity = TracePropagation.ActivitySource.StartActivity(
            $"{Topology.ReviewsQueue} process",
            ActivityKind.Consumer,
            propContext.ActivityContext);

        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", Topology.ReviewsQueue);

        var eventType = ea.BasicProperties.Type ?? string.Empty;
        var messageId = ea.BasicProperties.MessageId ?? Guid.NewGuid().ToString();
        var correlationId = GetHeaderValue(ea.BasicProperties.Headers, "x-correlation-id");
        var retryCount = GetRetryCount(ea.BasicProperties.Headers);

        // Частина 5.3 — Структуроване логування з бізнес-контекстом
        logger.LogInformation(
            "Received message {RoutingKey} [Type={EventType}, EventId={EventId}, CorrelationId={CorrelationId}, Retry={RetryCount}]",
            ea.RoutingKey, eventType, messageId, correlationId, retryCount);

        try
        {
            await ProcessMessageAsync(ea, ct);

            // Частина 3.2 — Підтвердження успішної обробки BasicAckAsync
            await channel.BasicAckAsync(deliveryTag: ea.DeliveryTag, multiple: false, cancellationToken: ct);

            logger.LogInformation(
                "Successfully acknowledged message {RoutingKey} (EventId={EventId})",
                ea.RoutingKey, messageId);
        }
        catch (JsonException ex)
        {
            // Частина 3.2, 5.1 — Некоректний JSON одразу в DLQ (BasicNackAsync без requeue)
            logger.LogError(ex,
                "Permanent error: Malformed JSON for message {RoutingKey} (EventId={EventId}). Sending to DLQ",
                ea.RoutingKey, messageId);

            await channel.BasicNackAsync(
                deliveryTag: ea.DeliveryTag,
                multiple: false,
                requeue: false,
                cancellationToken: ct);
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            // Частина 5.2 — Обробка тимчасових збоїв з лічильником x-retry-count
            if (retryCount < MaxRetries)
            {
                var nextRetry = retryCount + 1;
                logger.LogWarning(ex,
                    "Transient error on {RoutingKey} (EventId={EventId}). Re-publishing with x-retry-count={NextRetry}",
                    ea.RoutingKey, messageId, nextRetry);

                var retryProps = new BasicProperties
                {
                    Persistent = true,
                    ContentType = ea.BasicProperties.ContentType ?? "application/json",
                    MessageId = ea.BasicProperties.MessageId,
                    Type = ea.BasicProperties.Type,
                    Headers = ea.BasicProperties.Headers is not null
                        ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                        : new Dictionary<string, object?>()
                };
                retryProps.Headers["x-retry-count"] = nextRetry;

                // Публікуємо копію зі збільшеним лічильником, а оригінал підтверджуємо
                await channel.BasicPublishAsync(
                    exchange: Topology.CatalogEventsExchange,
                    routingKey: ea.RoutingKey,
                    mandatory: false,
                    basicProperties: retryProps,
                    body: ea.Body,
                    cancellationToken: ct);

                await channel.BasicAckAsync(deliveryTag: ea.DeliveryTag, multiple: false, cancellationToken: ct);
            }
            else
            {
                // Після вичерпання спроб — BasicNackAsync без requeue -> DLX -> DLQ
                logger.LogError(ex,
                    "Max retries ({MaxRetries}) reached for {RoutingKey} (EventId={EventId}). Nacking to DLQ",
                    MaxRetries, ea.RoutingKey, messageId);

                await channel.BasicNackAsync(
                    deliveryTag: ea.DeliveryTag,
                    multiple: false,
                    requeue: false,
                    cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            // Частина 3.2 — Постійні помилки без повернення в чергу (у DLQ)
            logger.LogError(ex,
                "Permanent error processing message {RoutingKey} (EventId={EventId}). Sending to DLQ",
                ea.RoutingKey, messageId);

            await channel.BasicNackAsync(
                deliveryTag: ea.DeliveryTag,
                multiple: false,
                requeue: false,
                cancellationToken: ct);
        }
    }

    private async Task ProcessMessageAsync(BasicDeliverEventArgs ea, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var processedEventsRepo = sp.GetRequiredService<IProcessedEventsRepository>();
        var reviewRepo = sp.GetRequiredService<IReviewRepository>();

        var json = Encoding.UTF8.GetString(ea.Body.Span);
        var routingKey = ea.RoutingKey;
        var eventType = ea.BasicProperties.Type ?? string.Empty;

        if (eventType == nameof(EventTitleChangedEvent) || routingKey == Topology.EventTitleChangedRoutingKey)
        {
            var @event = JsonSerializer.Deserialize<EventTitleChangedEvent>(json, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventTitleChangedEvent is null");

            // Частина 3.3 — Ідемпотентність: перевірка в MongoDB processedEvents
            if (!await processedEventsRepo.TryAddAsync(@event.EventId, nameof(EventTitleChangedEvent), ct))
            {
                logger.LogInformation("Event {EventId} already processed (idempotent skip)", @event.EventId);
                return;
            }

            // Частина 3.4 — Оновлення productName / eventTitleSnapshot в усіх відгуках (UpdateMany)
            var count = await reviewRepo.UpdateEventTitleSnapshotAsync(@event.EventPublicId.ToString(), @event.NewTitle, ct);
            logger.LogInformation("Updated EventTitleSnapshot to '{NewTitle}' in {Count} reviews for event {EventPublicId}",
                @event.NewTitle, count, @event.EventPublicId);
        }
        else if (eventType == nameof(EventRenamedEvent) || routingKey == Topology.EventRenamedRoutingKey)
        {
            var @event = JsonSerializer.Deserialize<EventRenamedEvent>(json, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventRenamedEvent is null");

            if (!await processedEventsRepo.TryAddAsync(@event.EventId, nameof(EventRenamedEvent), ct))
            {
                logger.LogInformation("Event {EventId} already processed (idempotent skip)", @event.EventId);
                return;
            }

            var count = await reviewRepo.UpdateEventTitleSnapshotAsync(@event.EventPublicId.ToString(), @event.NewName, ct);
            logger.LogInformation("Updated EventTitleSnapshot to '{NewName}' in {Count} reviews for event {EventPublicId}",
                @event.NewName, count, @event.EventPublicId);
        }
        else if (eventType == nameof(ProductRenamedEvent) || routingKey == Topology.ProductRenamedRoutingKey)
        {
            var @event = JsonSerializer.Deserialize<ProductRenamedEvent>(json, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized ProductRenamedEvent is null");

            if (!await processedEventsRepo.TryAddAsync(@event.EventId, nameof(ProductRenamedEvent), ct))
            {
                logger.LogInformation("Event {EventId} already processed (idempotent skip)", @event.EventId);
                return;
            }

            var count = await reviewRepo.UpdateEventTitleSnapshotAsync(@event.ProductId.ToString(), @event.NewName, ct);
            logger.LogInformation("Updated productName to '{NewName}' in {Count} reviews for product {ProductId}",
                @event.NewName, count, @event.ProductId);
        }
        else if (eventType == nameof(ProductPriceChangedEvent) || eventType == nameof(ProductPriceChangedIntegrationEvent) || routingKey == Topology.ProductPriceChangedRoutingKey)
        {
            var @event = JsonSerializer.Deserialize<ProductPriceChangedEvent>(json, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized ProductPriceChangedEvent is null");

            if (!await processedEventsRepo.TryAddAsync(@event.EventId, nameof(ProductPriceChangedEvent), ct))
            {
                logger.LogInformation("Event {EventId} already processed (idempotent skip)", @event.EventId);
                return;
            }

            // Price change in Catalog doesn't modify review historical fields
            logger.LogInformation("Processed ProductPriceChangedEvent for product {ProductId}", @event.ProductId);
        }
        else
        {
            using var doc = JsonDocument.Parse(json);
            logger.LogDebug("Received event with unhandled type {EventType}/{RoutingKey}; acknowledged", eventType, routingKey);
        }
    }

    private static bool IsTransient(Exception ex)
    {
        return ex switch
        {
            MongoException => true,
            TimeoutException => true,
            SocketException => true,
            _ => ex.InnerException is not null && IsTransient(ex.InnerException)
        };
    }

    private static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue("x-retry-count", out var raw) || raw is null)
            return 0;

        return raw switch
        {
            int i => i,
            long l => (int)l,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }

    private static string? GetHeaderValue(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
            return null;

        return raw switch
        {
            string s => s,
            byte[] b => Encoding.UTF8.GetString(b),
            _ => raw.ToString()
        };
    }
}
