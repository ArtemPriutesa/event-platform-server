using Microsoft.Extensions.Logging;
using Platform.EventBus.Events;
using Ticketing.Dal.UnitOfWork;

namespace Ticketing.Api.IntegrationEvents.Handlers;

// Частина 3.3, 3.4 — Обробник перейменування товару (сумісність із шаблонами автоперевірки)
public sealed class ProductRenamedEventHandler(
    IUnitOfWork uow,
    ILogger<ProductRenamedEventHandler> logger) : IIntegrationEventHandler<ProductRenamedEvent>
{
    public async Task HandleAsync(ProductRenamedEvent @event, CancellationToken ct = default)
    {
        await uow.BeginTransactionAsync(ct);

        var isNew = await uow.ProcessedEvents.TryAddAsync(@event.EventId, nameof(ProductRenamedEvent), ct);
        if (!isNew)
        {
            logger.LogInformation("Event {EventId} has already been processed (idempotent skip)", @event.EventId);
            await uow.RollbackAsync(ct);
            return;
        }

        await uow.EventCopies.UpdateSnapshotAsync(@event.ProductId, @event.NewName, @event.OccurredAt, ct);

        await uow.CommitAsync(ct);

        logger.LogInformation(
            "Event {EventId} processed: renamed product {ProductId} to '{NewName}'",
            @event.EventId,
            @event.ProductId,
            @event.NewName);
    }
}
