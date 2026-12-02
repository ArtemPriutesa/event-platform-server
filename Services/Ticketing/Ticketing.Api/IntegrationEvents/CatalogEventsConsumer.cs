using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry;
using Platform.EventBus.Events;
using Platform.EventBus.Serialization;
using Platform.EventBus.Topology;
using Platform.EventBus.Tracing;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Ticketing.Api.IntegrationEvents.Handlers;
using Ticketing.Dal.UnitOfWork;
using Ticketing.Domain.Exceptions;

namespace Ticketing.Api.IntegrationEvents;

// Частина 3.1 — Consumer як BackgroundService з ручним підтвердженням для сервісу Ticketing (Orders)
public class CatalogEventsConsumer(
    IConnection connection,
    IServiceScopeFactory scopes,
    ILogger<CatalogEventsConsumer> logger) : BackgroundService
{
    private const int MaxRetries = 3;
    private static readonly CreateChannelOptions ConfirmChannelOptions = new(
        publisherConfirmationsEnabled: true,
        publisherConfirmationTrackingEnabled: true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoffSeconds = 2;

        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            string? consumerTag = null;
            var shutdownTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                channel = await connection.CreateChannelAsync(ConfirmChannelOptions, cancellationToken: stoppingToken);
                channel.ChannelShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("RabbitMQ channel closed on {Queue}: {ReplyText}", Topology.OrdersQueue, args.ReplyText);
                    shutdownTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                await Topology.DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) => await OnMessageAsync(channel, ea, stoppingToken);

                consumerTag = await channel.BasicConsumeAsync(
                    queue: Topology.OrdersQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                backoffSeconds = 2;
                logger.LogInformation("CatalogEventsConsumer started listening on {Queue}", Topology.OrdersQueue);

                var stopTask = Task.Delay(Timeout.Infinite, stoppingToken);
                await Task.WhenAny(stopTask, shutdownTcs.Task);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation("CatalogEventsConsumer stopping on {Queue}", Topology.OrdersQueue);
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "CatalogEventsConsumer failed on {Queue}; retrying in {DelaySeconds}s", Topology.OrdersQueue, backoffSeconds);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                backoffSeconds = Math.Min(backoffSeconds * 2, 30);
            }
            finally
            {
                if (channel is not null)
                {
                    if (!string.IsNullOrWhiteSpace(consumerTag) && channel.IsOpen)
                    {
                        try
                        {
                            using var cancelCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await channel.BasicCancelAsync(consumerTag, noWait: false, cancelCts.Token);
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug(ex, "Failed to cancel RabbitMQ consumer {ConsumerTag} during shutdown", consumerTag);
                        }
                    }

                    await channel.DisposeAsync();
                }
            }
        }
    }

    private async Task OnMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var propContext = TracePropagation.Extract(ea.BasicProperties);
        var previousBaggage = Baggage.Current;
        Baggage.Current = propContext.Baggage;

        using var activity = TracePropagation.ActivitySource.StartActivity(
            $"{Topology.OrdersQueue} process",
            ActivityKind.Consumer,
            propContext.ActivityContext);

        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", Topology.OrdersQueue);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", ea.RoutingKey);
        activity?.SetTag("messaging.operation", "process");

        var eventType = ea.BasicProperties.Type ?? string.Empty;
        var messageId = ea.BasicProperties.MessageId ?? Guid.NewGuid().ToString();
        var correlationId = GetHeaderValue(ea.BasicProperties.Headers, "x-correlation-id")
            ?? ea.BasicProperties.CorrelationId;
        var retryCount = GetRetryCount(ea.BasicProperties.Headers);
        activity?.SetTag("messaging.message.id", messageId);

        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId,
            ["EventId"] = messageId,
            ["RoutingKey"] = ea.RoutingKey
        });

        logger.LogInformation(
            "Received message {RoutingKey} [Type={EventType}, EventId={EventId}, CorrelationId={CorrelationId}, Retry={RetryCount}]",
            ea.RoutingKey, eventType, messageId, correlationId, retryCount);

        try
        {
            await ProcessMessageAsync(ea, ct);

            await channel.BasicAckAsync(deliveryTag: ea.DeliveryTag, multiple: false, cancellationToken: CancellationToken.None);

            logger.LogInformation(
                "Successfully acknowledged message {RoutingKey} (EventId={EventId})",
                ea.RoutingKey, messageId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation(
                "Message processing cancelled due to shutdown for {RoutingKey} (EventId={EventId}); leaving unacked for redelivery",
                ea.RoutingKey, messageId);
        }
        catch (JsonException ex)
        {
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex,
                "Permanent error: Malformed JSON for message {RoutingKey} (EventId={EventId}). Sending to DLQ",
                ea.RoutingKey, messageId);

            await SafeNackAsync(channel, ea.DeliveryTag);
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);

            if (retryCount < MaxRetries)
            {
                var nextRetry = retryCount + 1;
                logger.LogWarning(ex,
                    "Transient error on {RoutingKey} (EventId={EventId}). Publishing to {RetryQueue} with x-retry-count={NextRetry}",
                    ea.RoutingKey, messageId, Topology.OrdersRetryQueue, nextRetry);

                var retryProps = new BasicProperties
                {
                    Persistent = true,
                    ContentType = ea.BasicProperties.ContentType ?? "application/json",
                    MessageId = ea.BasicProperties.MessageId,
                    CorrelationId = ea.BasicProperties.CorrelationId,
                    Type = ea.BasicProperties.Type,
                    Headers = ea.BasicProperties.Headers is not null
                        ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                        : new Dictionary<string, object?>()
                };
                retryProps.Headers["x-retry-count"] = nextRetry;
                retryProps.Headers["x-original-routing-key"] = ea.RoutingKey;

                try
                {
                    // Публікуємо лише у власну per-service retry-чергу з затримкою TTL
                    await channel.BasicPublishAsync(
                        exchange: string.Empty,
                        routingKey: Topology.OrdersRetryQueue,
                        mandatory: false,
                        basicProperties: retryProps,
                        body: ea.Body,
                        cancellationToken: ct);

                    await channel.BasicAckAsync(deliveryTag: ea.DeliveryTag, multiple: false, cancellationToken: CancellationToken.None);
                }
                catch (Exception retryEx)
                {
                    logger.LogError(retryEx, "Failed to enqueue retry for {RoutingKey} (EventId={EventId}); requeuing", ea.RoutingKey, messageId);
                    await SafeNackAsync(channel, ea.DeliveryTag, requeue: true);
                }
            }
            else
            {
                logger.LogError(ex,
                    "Max retries ({MaxRetries}) reached for {RoutingKey} (EventId={EventId}). Nacking to DLQ",
                    MaxRetries, ea.RoutingKey, messageId);

                await SafeNackAsync(channel, ea.DeliveryTag);
            }
        }
        catch (Exception ex)
        {
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex,
                "Permanent error processing message {RoutingKey} (EventId={EventId}). Sending to DLQ",
                ea.RoutingKey, messageId);

            await SafeNackAsync(channel, ea.DeliveryTag);
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    private async Task SafeNackAsync(IChannel channel, ulong deliveryTag, bool requeue = false)
    {
        if (!channel.IsOpen)
        {
            return;
        }

        try
        {
            await channel.BasicNackAsync(
                deliveryTag: deliveryTag,
                multiple: false,
                requeue: requeue,
                cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to NACK deliveryTag {DeliveryTag}", deliveryTag);
        }
    }

    private async Task ProcessMessageAsync(BasicDeliverEventArgs ea, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        var routingKey = GetHeaderValue(ea.BasicProperties.Headers, "x-original-routing-key") ?? ea.RoutingKey;
        var eventType = ea.BasicProperties.Type ?? string.Empty;

        if (eventType == nameof(EventTitleChangedEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.EventTitleChangedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<EventTitleChangedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventTitleChangedEvent is null");
            if (@event.EventPublicId == Guid.Empty || string.IsNullOrWhiteSpace(@event.NewTitle))
                throw new JsonException("EventTitleChangedEvent missing required fields.");
            var handler = sp.GetRequiredService<IIntegrationEventHandler<EventTitleChangedEvent>>();
            await handler.HandleAsync(@event, ct);
        }
        else if (eventType == nameof(EventRenamedEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.EventRenamedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<EventRenamedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventRenamedEvent is null");
            if (@event.EventPublicId == Guid.Empty || string.IsNullOrWhiteSpace(@event.NewName))
                throw new JsonException("EventRenamedEvent missing required fields.");
            var handler = sp.GetRequiredService<IIntegrationEventHandler<EventRenamedEvent>>();
            await handler.HandleAsync(@event, ct);
        }
        else if (eventType == nameof(ProductPriceChangedEvent) || eventType == nameof(ProductPriceChangedIntegrationEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.ProductPriceChangedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<ProductPriceChangedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized ProductPriceChangedEvent is null");
            if (@event.ProductId == Guid.Empty || string.IsNullOrWhiteSpace(@event.ProductName))
                throw new JsonException("ProductPriceChangedEvent missing required fields.");
            var handler = sp.GetRequiredService<IIntegrationEventHandler<ProductPriceChangedEvent>>();
            await handler.HandleAsync(@event, ct);
        }
        else if (eventType == nameof(ProductRenamedEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.ProductRenamedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<ProductRenamedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized ProductRenamedEvent is null");
            if (@event.ProductId == Guid.Empty || string.IsNullOrWhiteSpace(@event.NewName))
                throw new JsonException("ProductRenamedEvent missing required fields.");
            var handler = sp.GetRequiredService<IIntegrationEventHandler<ProductRenamedEvent>>();
            await handler.HandleAsync(@event, ct);
        }
        else if (eventType == nameof(EventCreatedEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.EventCreatedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<EventCreatedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventCreatedEvent is null");
            if (@event.EventPublicId == Guid.Empty || string.IsNullOrWhiteSpace(@event.Title))
                throw new JsonException("EventCreatedEvent missing required fields.");
            var uow = sp.GetRequiredService<IUnitOfWork>();
            await uow.ExecuteInTransactionAsync(async token =>
            {
                if (!await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventCreatedEvent), token))
                    return;
                await uow.EventCopies.UpsertAsync(@event.EventPublicId, @event.Title, @event.OccurredAt, token);
            }, ct);
        }
        else if (eventType == nameof(EventDeletedEvent) || (string.IsNullOrEmpty(eventType) && routingKey == Topology.EventDeletedRoutingKey))
        {
            var @event = JsonSerializer.Deserialize<EventDeletedEvent>(ea.Body.Span, JsonDefaults.Options)
                ?? throw new JsonException("Deserialized EventDeletedEvent is null");
            if (@event.EventPublicId == Guid.Empty)
                throw new JsonException("EventDeletedEvent missing required fields.");
            var uow = sp.GetRequiredService<IUnitOfWork>();
            await uow.ExecuteInTransactionAsync(async token =>
            {
                if (!await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventDeletedEvent), token))
                    return;
                await uow.EventCopies.DeleteAsync(@event.EventPublicId, token);
            }, ct);
        }
        else
        {
            using var doc = JsonDocument.Parse(ea.Body);
            logger.LogDebug("Received event with unhandled type {EventType}/{RoutingKey}; acknowledged as harmless", eventType, routingKey);
        }
    }

    private static bool IsTransient(Exception ex)
    {
        return ex switch
        {
            ConflictException => true,
            TimeoutException => true,
            SocketException => true,
            PostgresException pg => pg.IsTransient || pg.SqlState is PostgresErrorCodes.SerializationFailure
                or PostgresErrorCodes.DeadlockDetected
                or PostgresErrorCodes.AdminShutdown
                or PostgresErrorCodes.CrashShutdown
                or PostgresErrorCodes.CannotConnectNow,
            NpgsqlException npgsql => npgsql.IsTransient,
            _ => ex.InnerException is not null && IsTransient(ex.InnerException)
        };
    }

    private static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue("x-retry-count", out var raw) || raw is null)
            return 0;

        return raw switch
        {
            byte b => b,
            sbyte sb => sb,
            short sh => sh,
            ushort ush => ush,
            int i => i,
            uint ui => (int)Math.Min(ui, int.MaxValue),
            long l => (int)Math.Clamp(l, 0, int.MaxValue),
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }

    private static string? GetHeaderValue(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null)
            return null;

        object? raw = null;
        if (!headers.TryGetValue(key, out raw))
        {
            foreach (var pair in headers)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    raw = pair.Value;
                    break;
                }
            }
        }

        if (raw is null)
            return null;

        return raw switch
        {
            string s => s,
            byte[] b => Encoding.UTF8.GetString(b),
            _ => raw.ToString()
        };
    }
}
