using RabbitMQ.Client;

namespace Platform.EventBus.Topology;

// Частина 1.3 — Декларативна топологія RabbitMQ (Topic Exchange, черги, DLX/DLQ, bindings)
public static class Topology
{
    // Exchanges
    public const string CatalogEventsExchange = "catalog-events";
    public const string OrdersEventsExchange = "orders-events";

    // DLX (Fanout DLX для кожного споживача)
    public const string OrdersDlx = "orders.catalog-sync.dlx";
    public const string ReviewsDlx = "reviews.catalog-sync.dlx";

    // Черги споживачів
    public const string OrdersQueue = "orders.catalog-sync";
    public const string ReviewsQueue = "reviews.catalog-sync";

    // Черги затриманого повтору (per-service retry delay queues)
    public const string OrdersRetryQueue = "orders.catalog-sync.retry";
    public const string ReviewsRetryQueue = "reviews.catalog-sync.retry";
    public const int RetryDelayMilliseconds = 5_000;

    // DLQ
    public const string OrdersDlq = "orders.catalog-sync.dlq";
    public const string ReviewsDlq = "reviews.catalog-sync.dlq";

    // Routing key patterns
    public const string EventBindingKey = "event.*";
    public const string ProductBindingKey = "product.*";

    // Specific routing keys
    public const string EventCreatedRoutingKey = "event.created";
    public const string EventTitleChangedRoutingKey = "event.title_changed";
    public const string EventRenamedRoutingKey = "event.renamed";
    public const string EventDeletedRoutingKey = "event.deleted";
    public const string EventStatusChangedRoutingKey = "event.status_changed";

    public const string ReservationStatusChangedRoutingKey = "reservation.status_changed";
    public const string TicketTypePriceChangedRoutingKey = "ticket_type.price_changed";

    // Compatibility routing keys
    public const string ProductCreatedRoutingKey = "product.created";
    public const string ProductPriceChangedRoutingKey = "product.price_changed";
    public const string ProductRenamedRoutingKey = "product.renamed";
    public const string ProductDeletedRoutingKey = "product.deleted";
    public const string OrderStatusChangedRoutingKey = "order.status_changed";

    public static async Task DeclareTopologyAsync(IChannel ch, CancellationToken ct = default)
    {
        // 1. Оголошення основних Topic Exchanges
        await ch.ExchangeDeclareAsync(
            exchange: CatalogEventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        await ch.ExchangeDeclareAsync(
            exchange: OrdersEventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        // 2. Оголошення DLX (Dead Letter Exchanges)
        await ch.ExchangeDeclareAsync(
            exchange: OrdersDlx,
            type: ExchangeType.Fanout,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        await ch.ExchangeDeclareAsync(
            exchange: ReviewsDlx,
            type: ExchangeType.Fanout,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        // 3. Оголошення DLQ (Dead Letter Queues)
        await ch.QueueDeclareAsync(
            queue: OrdersDlq,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        await ch.QueueDeclareAsync(
            queue: ReviewsDlq,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);

        // Прив'язка DLQ до DLX
        await ch.QueueBindAsync(
            queue: OrdersDlq,
            exchange: OrdersDlx,
            routingKey: string.Empty,
            arguments: null,
            cancellationToken: ct);

        await ch.QueueBindAsync(
            queue: ReviewsDlq,
            exchange: ReviewsDlx,
            routingKey: string.Empty,
            arguments: null,
            cancellationToken: ct);

        // 4. Оголошення робочих черг із x-dead-letter-exchange
        var ordersQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = OrdersDlx
        };

        await ch.QueueDeclareAsync(
            queue: OrdersQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: ordersQueueArgs,
            cancellationToken: ct);

        var reviewsQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = ReviewsDlx
        };

        await ch.QueueDeclareAsync(
            queue: ReviewsQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: reviewsQueueArgs,
            cancellationToken: ct);

        // 4b. Оголошення per-service retry-черг із TTL та поверненням лише у власну чергу
        var ordersRetryArgs = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = RetryDelayMilliseconds,
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = OrdersQueue
        };

        await ch.QueueDeclareAsync(
            queue: OrdersRetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: ordersRetryArgs,
            cancellationToken: ct);

        var reviewsRetryArgs = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = RetryDelayMilliseconds,
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = ReviewsQueue
        };

        await ch.QueueDeclareAsync(
            queue: ReviewsRetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: reviewsRetryArgs,
            cancellationToken: ct);

        // 5. Прив'язка черг до catalog-events
        await ch.QueueBindAsync(
            queue: OrdersQueue,
            exchange: CatalogEventsExchange,
            routingKey: EventBindingKey,
            arguments: null,
            cancellationToken: ct);

        await ch.QueueBindAsync(
            queue: OrdersQueue,
            exchange: CatalogEventsExchange,
            routingKey: ProductBindingKey,
            arguments: null,
            cancellationToken: ct);

        await ch.QueueBindAsync(
            queue: ReviewsQueue,
            exchange: CatalogEventsExchange,
            routingKey: EventBindingKey,
            arguments: null,
            cancellationToken: ct);

        await ch.QueueBindAsync(
            queue: ReviewsQueue,
            exchange: CatalogEventsExchange,
            routingKey: ProductBindingKey,
            arguments: null,
            cancellationToken: ct);
    }
}
