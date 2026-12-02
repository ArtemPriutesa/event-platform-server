using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Platform.ServiceDefaults.Caching;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Ідемпотентний обробник перейменування події
public sealed class EventRenamedEventHandler(
    IUnitOfWork uow,
    IHybridCache cache,
    ILogger<EventRenamedEventHandler> logger) : IIntegrationEventHandler<EventRenamedEvent>
{
    public async Task HandleAsync(EventRenamedEvent @event, CancellationToken ct = default)
    {
        var (processed, updatedIds) = await uow.ExecuteInTransactionAsync(async token =>
        {
            var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(EventRenamedEvent), token);
            if (!isNew)
            {
                return (false, (IReadOnlyList<long>)[]);
            }

            var ids = await uow.EventCopies.UpdateSnapshotAsync(@event.EventPublicId, @event.NewName, @event.OccurredAt, token);
            await uow.SaveChangesAsync(token);
            return (true, ids);
        }, ct);

        if (!processed)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            return;
        }

        var tasks = updatedIds
            .Select(id => cache.RemoveAsync($"catalog:product:{id}", "event renamed", ct))
            .Append(cache.RemoveAsync("catalog:products:list", "event renamed", ct));
        await Task.WhenAll(tasks);

        logger.LogInformation(
            "Event {EventId} processed: renamed event {EventPublicId} to '{NewName}'",
            @event.EventId,
            @event.EventPublicId,
            @event.NewName);
    }
}
