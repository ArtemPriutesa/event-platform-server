using Microsoft.EntityFrameworkCore;
using Ticketing.Dal.Persistence;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

// Частина 3.3 — Реалізація репозиторію оброблених подій
public sealed class ProcessedEventsRepository(TicketingDbContext context) : IProcessedEventsRepository
{
    public async Task<bool> TryAddAsync(Guid eventId, string eventType, CancellationToken ct = default)
    {
        var existing = await context.ProcessedEvents.AnyAsync(e => e.EventId == eventId, ct);
        if (existing)
        {
            return false;
        }

        context.ProcessedEvents.Add(new ProcessedEvent
        {
            EventId = eventId,
            EventType = eventType,
            ProcessedAt = DateTimeOffset.UtcNow
        });
        return true;
    }

    public Task<bool> HasBeenProcessedAsync(Guid eventId, CancellationToken ct = default)
        => context.ProcessedEvents.AnyAsync(e => e.EventId == eventId, ct);
}
