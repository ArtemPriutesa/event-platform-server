using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Ідемпотентний обробник зміни назви події
public sealed class EventTitleChangedEventHandler(
    IUnitOfWork uow,
    ILogger<EventTitleChangedEventHandler> logger) : IIntegrationEventHandler<EventTitleChangedEvent>
{
    public async Task HandleAsync(EventTitleChangedEvent @event, CancellationToken ct = default)
    {
        await uow.BeginTransactionAsync(ct);

        // Частина 3.3 — Перевірка та збереження EventId в таблиці ProcessedEvents
        var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventTitleChangedEvent), ct);
        if (!isNew)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            await uow.RollbackAsync(ct);
            return;
        }

        // Частина 3.4 — Оновлення знімка в ticket_types та локальної копії Event
        await uow.EventCopies.UpdateSnapshotAsync(@event.EventPublicId, @event.NewTitle, @event.OccurredAt, ct);

        await uow.CommitAsync(ct);

        logger.LogInformation(
            "Event {EventId} processed: updated EventTitleSnapshot for event {EventPublicId} to '{NewTitle}'",
            @event.EventId,
            @event.EventPublicId,
            @event.NewTitle);
    }
}
