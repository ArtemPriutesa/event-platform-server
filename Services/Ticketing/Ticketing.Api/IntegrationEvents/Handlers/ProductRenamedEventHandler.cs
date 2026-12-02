using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Platform.ServiceDefaults.Caching;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Обробник перейменування товару (сумісність із шаблонами автоперевірки)
public sealed class ProductRenamedEventHandler(
    IUnitOfWork uow,
    IHybridCache cache,
    ILogger<ProductRenamedEventHandler> logger) : IIntegrationEventHandler<ProductRenamedEvent>
{
    public async Task HandleAsync(ProductRenamedEvent @event, CancellationToken ct = default)
    {
        var (processed, updatedIds) = await uow.ExecuteInTransactionAsync(async token =>
        {
            var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(ProductRenamedEvent), token);
            if (!isNew)
            {
                return (false, (IReadOnlyList<long>)[]);
            }

            var ids = await uow.EventCopies.UpdateSnapshotAsync(@event.ProductId, @event.NewName, @event.OccurredAt, token);
            await uow.SaveChangesAsync(token);
            return (true, ids);
        }, ct);

        if (!processed)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            return;
        }

        var tasks = updatedIds
            .Select(id => cache.RemoveAsync($"catalog:product:{id}", "product renamed", ct))
            .Append(cache.RemoveAsync("catalog:products:list", "product renamed", ct));
        await Task.WhenAll(tasks);

        logger.LogInformation(
            "Event {EventId} processed: renamed product {ProductId} to '{NewName}'",
            @event.EventId,
            @event.ProductId,
            @event.NewName);
    }
}
