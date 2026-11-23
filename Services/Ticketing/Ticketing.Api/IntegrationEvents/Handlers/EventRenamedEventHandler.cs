using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Ідемпотентний обробник перейменування події
public sealed class EventRenamedEventHandler(
    IUnitOfWork uow,
    ILogger<EventRenamedEventHandler> logger) : IIntegrationEventHandler<EventRenamedEvent>
{
    public async Task HandleAsync(EventRenamedEvent @event, CancellationToken ct = default)
    {
        await uow.BeginTransactionAsync(ct);

        var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventRenamedEvent), ct);
        if (!isNew)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            await uow.RollbackAsync(ct);
            return;
        }

        await uow.EventCopies.UpdateSnapshotAsync(@event.EventPublicId, @event.NewName, @event.OccurredAt, ct);

        await uow.CommitAsync(ct);

        logger.LogInformation(
            "Event {EventId} processed: renamed event {EventPublicId} to '{NewName}'",
            @event.EventId,
            @event.EventPublicId,
            @event.NewName);
    }
}
