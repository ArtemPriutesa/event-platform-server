namespace Ticketing.Domain.Entities;

// Частина 3.3 — dbo.ProcessedEvents (сутність для відстеження оброблених подій та ідемпотентності)
public sealed class ProcessedEvent
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public DateTimeOffset ProcessedAt { get; set; } = DateTimeOffset.UtcNow;
}
