using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Platform.ServiceDefaults.Caching;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Обробник зміни ціни товару (сумісність із шаблонами автоперевірки)
public sealed class ProductPriceChangedEventHandler(
    IUnitOfWork uow,
    IHybridCache cache,
    ILogger<ProductPriceChangedEventHandler> logger) : IIntegrationEventHandler<ProductPriceChangedEvent>
{
    public async Task HandleAsync(ProductPriceChangedEvent @event, CancellationToken ct = default)
    {
        var (processed, updatedIds) = await uow.ExecuteInTransactionAsync(async token =>
        {
            var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(ProductPriceChangedEvent), token);
            if (!isNew)
            {
                return (false, (IReadOnlyList<long>)[]);
            }

            var ids = await uow.EventCopies.UpdateSnapshotAsync(@event.ProductId, @event.ProductName, @event.OccurredAt, token);
            await uow.SaveChangesAsync(token);
            return (true, ids);
        }, ct);

        if (!processed)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            return;
        }

        var tasks = updatedIds
            .Select(id => cache.RemoveAsync($"catalog:product:{id}", "product price changed", ct))
            .Append(cache.RemoveAsync("catalog:products:list", "product price changed", ct));
        await Task.WhenAll(tasks);

        logger.LogInformation(
            "Event {EventId} processed: synced catalog snapshot for product {ProductId} (NewPrice={NewPrice})",
            @event.EventId,
            @event.ProductId,
            @event.NewPrice);
    }
}
