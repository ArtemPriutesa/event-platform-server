using Microsoft.EntityFrameworkCore;
using Ticketing.Dal.Persistence;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

// Частина 3.4 — Реплікація копій даних за політикою дублювання
public sealed class EventCopyRepository(TicketingDbContext context) : IEventCopyRepository
{
    public async Task UpsertAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default)
    {
        var copy = await context.EventCopies.FirstOrDefaultAsync(e => e.EventPublicId == eventPublicId, ct);
        if (copy is null)
        {
            context.EventCopies.Add(new EventCatalogCopy
            {
                EventPublicId = eventPublicId,
                Title = title,
                LastEventAt = occurredAt,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }
        else if (occurredAt >= copy.LastEventAt)
        {
            copy.Title = title;
            copy.LastEventAt = occurredAt;
            copy.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    public async Task UpdateSnapshotAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default)
    {
        await UpsertAsync(eventPublicId, title, occurredAt, ct);

        // Оновлюємо знімок у типах квитків (TicketTypes)
        // За політикою Лаб. 01: історичні знімки в ReservationItems НЕ змінюються
        var ticketTypes = await context.TicketTypes
            .Where(t => t.EventPublicId == eventPublicId)
            .ToListAsync(ct);

        foreach (var ticketType in ticketTypes)
        {
            ticketType.UpdateEventTitleSnapshot(title);
        }
    }

    public async Task DeleteAsync(Guid eventPublicId, CancellationToken ct = default)
    {
        var copy = await context.EventCopies.FirstOrDefaultAsync(e => e.EventPublicId == eventPublicId, ct);
        if (copy is not null)
        {
            context.EventCopies.Remove(copy);
        }
    }
}
