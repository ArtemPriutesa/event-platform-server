using Microsoft.EntityFrameworkCore;
using Ticketing.Dal.Persistence;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

// Частина 3.4 — Реплікація копій даних за політикою дублювання
public sealed class EventCopyRepository(TicketingDbContext context) : IEventCopyRepository
{
    public async Task<bool> UpsertAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var affected = await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO event_catalog_copies (event_public_id, title, last_event_at, created_at)
            VALUES ({eventPublicId}, {title}, {occurredAt}, {now})
            ON CONFLICT (event_public_id) DO UPDATE
            SET title = EXCLUDED.title,
                last_event_at = EXCLUDED.last_event_at,
                updated_at = {now}
            WHERE EXCLUDED.last_event_at >= event_catalog_copies.last_event_at
            """,
            ct);
        return affected > 0;
    }

    public async Task<IReadOnlyList<long>> UpdateSnapshotAsync(Guid eventPublicId, string title, DateTimeOffset occurredAt, CancellationToken ct = default)
    {
        var applied = await UpsertAsync(eventPublicId, title, occurredAt, ct);
        if (!applied)
        {
            return [];
        }

        // Оновлюємо знімок у типах квитків (TicketTypes) лише якщо подія актуальна
        // За політикою Лаб. 01: історичні знімки в ReservationItems НЕ змінюються
        var ticketTypes = await context.TicketTypes
            .Where(t => t.EventPublicId == eventPublicId)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        var updatedIds = new List<long>(ticketTypes.Count);
        foreach (var ticketType in ticketTypes)
        {
            ticketType.UpdateEventTitleSnapshot(title);
            updatedIds.Add(ticketType.Id);
        }

        return updatedIds;
    }

    public async Task DeleteAsync(Guid eventPublicId, CancellationToken ct = default)
    {
        await context.EventCopies
            .Where(e => e.EventPublicId == eventPublicId)
            .ExecuteDeleteAsync(ct);
    }
}
