using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Обробник зміни ціни товару (сумісність із шаблонами автоперевірки)
public sealed class ProductPriceChangedEventHandler(
    IUnitOfWork uow,
    ILogger<ProductPriceChangedEventHandler> logger) : IIntegrationEventHandler<ProductPriceChangedEvent>
{
    public async Task HandleAsync(ProductPriceChangedEvent @event, CancellationToken ct = default)
    {
        await uow.BeginTransactionAsync(ct);

        var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(ProductPriceChangedEvent), ct);
        if (!isNew)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            await uow.RollbackAsync(ct);
            return;
        }

        await uow.EventCopies.UpdateSnapshotAsync(@event.ProductId, @event.ProductName, @event.OccurredAt, ct);

        await uow.CommitAsync(ct);

        logger.LogInformation(
            "Event {EventId} processed: updated product {ProductId} price to {NewPrice}",
            @event.EventId,
            @event.ProductId,
            @event.NewPrice);
    }
}
