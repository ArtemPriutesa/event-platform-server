using Platform.EventBus.Events;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.2 — Інтерфейс обробника інтеграційної події
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct = default);
}
