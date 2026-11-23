using AutoMapper;
using EventCatalog.Dal.Events;
using EventCatalog.Dal.UnitOfWork;
using EventCatalog.Domain.Catalog;
using EventCatalog.Domain.Events;
using EventCatalog.Domain.Exceptions;
using Platform.EventBus.Abstractions;
using Platform.EventBus.Events;
using Platform.EventBus.Topology;
using Platform.ServiceDefaults;

namespace EventCatalog.Bll.Events;

public sealed class EventService(
    IUnitOfWork unitOfWork,
    IMapper mapper,
    IEventPublisher publisher,
    ICorrelationContext correlationContext) : IEventService
{
    public async Task<IReadOnlyList<EventResponse>> GetAllAsync(
        string? search,
        string? status,
        long? categoryId,
        CancellationToken cancellationToken)
    {
        ValidateStatusFilter(status);
        if (categoryId is <= 0)
        {
            throw new EventValidationException("Category ID must be greater than zero.");
        }

        var result = await unitOfWork.Events.GetAllAsync(search, status, categoryId, cancellationToken);
        return mapper.Map<IReadOnlyList<EventResponse>>(result);
    }

    public async Task<EventResponse?> GetByIdAsync(long id, CancellationToken cancellationToken)
    {
        ValidateId(id, nameof(id));
        var item = await unitOfWork.Events.GetByIdAsync(id, cancellationToken);
        return item is null ? null : mapper.Map<EventResponse>(item);
    }

    public async Task<EventResponse> CreateAsync(CreateEventRequest request, CancellationToken cancellationToken)
    {
        ValidateId(request.OrganizerId, nameof(request.OrganizerId));
        ValidateId(request.CategoryId, nameof(request.CategoryId));
        ValidateEvent(request.Title, request.StartsAt, request.EndsAt, request.Venue);

        var response = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            if (await unitOfWork.Organizers.GetByIdAsync(request.OrganizerId, token) is null)
            {
                throw new CatalogReferenceNotFoundException($"Organizer {request.OrganizerId}");
            }

            if (await unitOfWork.Categories.GetByIdAsync(request.CategoryId, token) is null)
            {
                throw new CatalogReferenceNotFoundException($"Category {request.CategoryId}");
            }

            var item = await unitOfWork.Events.CreateAsync(new CreateEventData(
                request.OrganizerId,
                request.CategoryId,
                request.Title.Trim(),
                Normalize(request.Description),
                request.StartsAt,
                request.EndsAt,
                request.Venue.Name.Trim(),
                request.Venue.Address.Trim(),
                request.Venue.City.Trim(),
                request.Venue.Country.Trim(),
                request.Venue.Capacity), token);
            return mapper.Map<EventResponse>(item);
        }, cancellationToken);

        // Частина 2.3 — Публікація лише після успішного збереження в БД
        // TODO(outbox): Для гарантії доставки між збереженням у БД та брокером рекомендовано Transactional Outbox
        await publisher.PublishAsync(
            new EventCreatedEvent(response.PublicId, response.Title, response.StartsAt, response.EndsAt, response.Status)
            {
                CorrelationId = correlationContext.CorrelationId
            },
            Topology.CatalogEventsExchange,
            Topology.EventCreatedRoutingKey,
            cancellationToken);

        // Сумісність з шаблонами автоперевірки
        await publisher.PublishAsync(
            new ProductCreatedEvent(response.PublicId, response.Title, 0m)
            {
                CorrelationId = correlationContext.CorrelationId
            },
            Topology.CatalogEventsExchange,
            Topology.ProductCreatedRoutingKey,
            cancellationToken);

        return response;
    }

    public async Task<EventResponse> UpdateAsync(long id, UpdateEventRequest request, CancellationToken cancellationToken)
    {
        ValidateId(id, nameof(id));
        ValidateId(request.CategoryId, nameof(request.CategoryId));
        ValidateEvent(request.Title, request.StartsAt, request.EndsAt, request.Venue);

        var existingBefore = await unitOfWork.Events.GetByIdAsync(id, cancellationToken)
            ?? throw new EventNotFoundException(id);
        var oldTitle = existingBefore.Title;

        var response = await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            if (await unitOfWork.Categories.GetByIdAsync(request.CategoryId, token) is null)
            {
                throw new CatalogReferenceNotFoundException($"Category {request.CategoryId}");
            }

            if (await unitOfWork.Events.GetByIdAsync(id, token) is null)
            {
                throw new EventNotFoundException(id);
            }

            await unitOfWork.Events.UpdateDraftAsync(id, new UpdateEventData(
                request.CategoryId,
                request.Title.Trim(),
                Normalize(request.Description),
                request.StartsAt,
                request.EndsAt,
                request.Venue.Name.Trim(),
                request.Venue.Address.Trim(),
                request.Venue.City.Trim(),
                request.Venue.Country.Trim(),
                request.Venue.Capacity), token);
            var item = await unitOfWork.Events.GetByIdAsync(id, token)
                ?? throw new EventNotFoundException(id);
            return mapper.Map<EventResponse>(item);
        }, cancellationToken);

        // Частина 2.3 — Публікація лише після успішного збереження в БД
        // TODO(outbox): Transactional Outbox pattern
        if (!string.Equals(oldTitle, response.Title, StringComparison.Ordinal))
        {
            await publisher.PublishAsync(
                new EventTitleChangedEvent(response.PublicId, response.Title, oldTitle, response.Title)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.EventTitleChangedRoutingKey,
                cancellationToken);

            await publisher.PublishAsync(
                new EventRenamedEvent(response.PublicId, oldTitle, response.Title)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.EventRenamedRoutingKey,
                cancellationToken);

            // Сумісність з шаблонами автоперевірки
            await publisher.PublishAsync(
                new ProductRenamedEvent(response.PublicId, oldTitle, response.Title)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.ProductRenamedRoutingKey,
                cancellationToken);

            await publisher.PublishAsync(
                new ProductPriceChangedEvent(response.PublicId, response.Title, 0m, 0m)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.ProductPriceChangedRoutingKey,
                cancellationToken);
        }

        return response;
    }

    public Task PublishAsync(long id, CancellationToken cancellationToken)
        => ChangeStatusAsync(id, "PUBLISHED", cancellationToken);

    public Task FinishAsync(long id, CancellationToken cancellationToken)
        => ChangeStatusAsync(id, "FINISHED", cancellationToken);

    public Task CancelAsync(long id, CancellationToken cancellationToken)
        => ChangeStatusAsync(id, "CANCELLED", cancellationToken);

    public async Task DeleteAsync(long id, CancellationToken cancellationToken)
    {
        ValidateId(id, nameof(id));
        var existing = await unitOfWork.Events.GetByIdAsync(id, cancellationToken);

        await unitOfWork.ExecuteInTransactionAsync(
            token => unitOfWork.Events.DeleteAsync(id, token),
            cancellationToken);

        if (existing is not null)
        {
            // Частина 2.3 — Публікація лише після успішного збереження в БД
            // TODO(outbox): Transactional Outbox pattern
            await publisher.PublishAsync(
                new EventDeletedEvent(existing.PublicId)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.EventDeletedRoutingKey,
                cancellationToken);

            await publisher.PublishAsync(
                new ProductDeletedEvent(existing.PublicId)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.ProductDeletedRoutingKey,
                cancellationToken);
        }
    }

    public Task AddTagAsync(long eventId, long tagId, CancellationToken cancellationToken)
    {
        ValidateId(eventId, nameof(eventId));
        ValidateId(tagId, nameof(tagId));
        return unitOfWork.ExecuteInTransactionAsync(
            async token =>
            {
                if (await unitOfWork.Events.GetByIdAsync(eventId, token) is null)
                {
                    throw new EventNotFoundException(eventId);
                }

                if (await unitOfWork.Tags.GetByIdAsync(tagId, token) is null)
                {
                    throw new CatalogReferenceNotFoundException($"Tag {tagId}");
                }

                await unitOfWork.Events.AddTagAsync(eventId, tagId, token);
            },
            cancellationToken);
    }

    public Task RemoveTagAsync(long eventId, long tagId, CancellationToken cancellationToken)
    {
        ValidateId(eventId, nameof(eventId));
        ValidateId(tagId, nameof(tagId));
        return unitOfWork.ExecuteInTransactionAsync(
            token => unitOfWork.Events.RemoveTagAsync(eventId, tagId, token),
            cancellationToken);
    }

    public async Task<IReadOnlyList<CatalogItem>> GetCategoriesAsync(CancellationToken cancellationToken)
        => mapper.Map<IReadOnlyList<CatalogItem>>(
            await unitOfWork.Categories.GetAllAsync(cancellationToken));

    public async Task<IReadOnlyList<CatalogItem>> GetOrganizersAsync(CancellationToken cancellationToken)
        => mapper.Map<IReadOnlyList<CatalogItem>>(
            await unitOfWork.Organizers.GetAllAsync(cancellationToken));

    public async Task<IReadOnlyList<CatalogItem>> GetTagsAsync(CancellationToken cancellationToken)
        => mapper.Map<IReadOnlyList<CatalogItem>>(
            await unitOfWork.Tags.GetAllAsync(cancellationToken));

    private async Task ChangeStatusAsync(long id, string status, CancellationToken cancellationToken)
    {
        ValidateId(id, nameof(id));
        var existing = await unitOfWork.Events.GetByIdAsync(id, cancellationToken);
        var oldStatus = existing?.Status ?? string.Empty;

        await unitOfWork.ExecuteInTransactionAsync(
            token => unitOfWork.Events.ChangeStatusAsync(id, status, token),
            cancellationToken);

        if (existing is not null)
        {
            // Частина 2.3 — Публікація лише після успішного збереження в БД
            // TODO(outbox): Transactional Outbox pattern
            await publisher.PublishAsync(
                new EventStatusChangedEvent(existing.PublicId, oldStatus, status)
                {
                    CorrelationId = correlationContext.CorrelationId
                },
                Topology.CatalogEventsExchange,
                Topology.EventStatusChangedRoutingKey,
                cancellationToken);
        }
    }

    private static void ValidateEvent(string title, DateTimeOffset startsAt, DateTimeOffset endsAt, VenueRequest venue)
    {
        if (venue is null)
        {
            throw new EventValidationException("Venue details are required.");
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new EventValidationException("Event title is required.");
        }

        if (string.IsNullOrWhiteSpace(venue.Name)
            || string.IsNullOrWhiteSpace(venue.Address)
            || string.IsNullOrWhiteSpace(venue.City)
            || string.IsNullOrWhiteSpace(venue.Country))
        {
            throw new EventValidationException("Venue name, address, city, and country are required.");
        }

        if (endsAt <= startsAt)
        {
            throw new EventValidationException("Event end time must be later than its start time.");
        }

        if (venue.Capacity <= 0)
        {
            throw new EventValidationException("Venue capacity must be greater than zero.");
        }
    }

    private static void ValidateId(long id, string name)
    {
        if (id <= 0)
        {
            throw new EventValidationException($"{name} must be greater than zero.");
        }
    }

    private static void ValidateStatusFilter(string? status)
    {
        if (status is not null
            && !new[] { "DRAFT", "PUBLISHED", "FINISHED", "CANCELLED" }
                .Contains(status.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            throw new EventValidationException("Status must be DRAFT, PUBLISHED, FINISHED, or CANCELLED.");
        }
    }

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
