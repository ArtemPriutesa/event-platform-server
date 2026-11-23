namespace Ticketing.Domain.Entities;

// Частина 3.4 — Локальна копія сутності Event з колонкою LastEventAt
public sealed class EventCatalogCopy
{
    public Guid EventPublicId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset LastEventAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
}
