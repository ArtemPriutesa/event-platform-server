namespace Platform.EventBus.Events;

// Частина 2.1 — Базовий тип інтеграційної події
public abstract record IntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string? CorrelationId { get; init; }
}

// Частина 2.1 — Події домену EventCatalog (Entity: Event)
public record EventTitleChangedEvent(Guid EventPublicId, string EventName, string OldTitle, string NewTitle) : IntegrationEvent;
public record EventRenamedEvent(Guid EventPublicId, string OldName, string NewName) : IntegrationEvent;
public record EventCreatedEvent(Guid EventPublicId, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status) : IntegrationEvent;
public record EventDeletedEvent(Guid EventPublicId) : IntegrationEvent;
public record EventStatusChangedEvent(Guid EventPublicId, string OldStatus, string NewStatus) : IntegrationEvent;

// Частина 2.1 — Події домену Ticketing (Status Entity: Reservation)
public record ReservationStatusChangedEvent(Guid ReservationId, string OldStatus, string NewStatus) : IntegrationEvent;
public record TicketTypePriceChangedEvent(long TicketTypeId, Guid EventPublicId, string Name, decimal OldPrice, decimal NewPrice) : IntegrationEvent;

// Сумісність з шаблонами автоперевірки (Product/Order)
public record ProductPriceChangedEvent(Guid ProductId, string ProductName, decimal OldPrice, decimal NewPrice) : IntegrationEvent;
public record ProductPriceChangedIntegrationEvent(Guid ProductId, string ProductName, decimal OldPrice, decimal NewPrice) : IntegrationEvent;
public record ProductRenamedEvent(Guid ProductId, string OldName, string NewName) : IntegrationEvent;
public record ProductCreatedEvent(Guid ProductId, string ProductName, decimal Price) : IntegrationEvent;
public record ProductDeletedEvent(Guid ProductId) : IntegrationEvent;
public record OrderStatusChangedEvent(Guid OrderId, string OldStatus, string NewStatus) : IntegrationEvent;
