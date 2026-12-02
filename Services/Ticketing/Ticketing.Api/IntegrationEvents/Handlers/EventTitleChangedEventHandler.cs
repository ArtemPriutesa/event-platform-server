using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Platform.ServiceDefaults.Caching;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Ідемпотентний обробник зміни назви події
public sealed class EventTitleChangedEventHandler(
    IUnitOfWork uow,
    IHybridCache cache,
    ILogger<EventTitleChangedEventHandler> logger) : IIntegrationEventHandler<EventTitleChangedEvent>
{
    public async Task HandleAsync(EventTitleChangedEvent @event, CancellationToken ct = default)
    {
        var (processed, updatedIds) = await uow.ExecuteInTransactionAsync(async token =>
        {
            var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventTitleChangedEvent), token);
            if (!isNew)
            {
                return (false, (IReadOnlyList<long>)[]);
            }

            var ids = await uow.EventCopies.UpdateSnapshotAsync(@event.EventPublicId, @event.NewTitle, @event.OccurredAt, token);
            await uow.SaveChangesAsync(token);
            return (true, ids);
        }, ct);

        if (!processed)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            return;
        }

        await InvalidateCacheAsync(updatedIds, "event title changed", ct);

        logger.LogInformation(
            "Event {EventId} processed: updated EventTitleSnapshot for event {EventPublicId} to '{NewTitle}'",
            @event.EventId,
            @event.EventPublicId,
            @event.NewTitle);
    }

    private Task InvalidateCacheAsync(IReadOnlyList<long> ticketTypeIds, string reason, CancellationToken ct)
    {
        var tasks = ticketTypeIds
            .Select(id => cache.RemoveAsync($"catalog:product:{id}", reason, ct))
            .Append(cache.RemoveAsync("catalog:products:list", reason, ct));
        return Task.WhenAll(tasks);
    }
}
