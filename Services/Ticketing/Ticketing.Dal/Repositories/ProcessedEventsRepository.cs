using Microsoft.EntityFrameworkCore;
using Ticketing.Dal.Persistence;
using Ticketing.Domain.Entities;

namespace Ticketing.Dal.Repositories;

// Частина 3.3 — Реалізація репозиторію оброблених подій
public sealed class ProcessedEventsRepository(TicketingDbContext context) : IProcessedEventsRepository
{
    public async Task<bool> TryAddAsync(Guid eventId, string eventType, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var inserted = await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO processed_events (event_id, event_type, processed_at)
            VALUES ({eventId}, {eventType}, {now})
            ON CONFLICT (event_id) DO NOTHING
            """,
            ct);
        return inserted > 0;
    }

    public Task<bool> HasBeenProcessedAsync(Guid eventId, CancellationToken ct = default)
        => context.ProcessedEvents.AnyAsync(e => e.EventId == eventId, ct);
}
