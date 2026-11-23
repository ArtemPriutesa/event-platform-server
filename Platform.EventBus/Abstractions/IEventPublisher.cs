using Platform.EventBus.Events;

namespace Platform.EventBus.Abstractions;

// Частина 2.2 — Інтерфейс публікатора подій
public interface IEventPublisher
{
    Task PublishAsync<T>(T @event, string exchange, string routingKey, CancellationToken ct = default)
        where T : IntegrationEvent;
}
