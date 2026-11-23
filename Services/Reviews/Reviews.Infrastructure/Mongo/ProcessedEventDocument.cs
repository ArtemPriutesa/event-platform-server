using MongoDB.Bson.Serialization.Attributes;

namespace Reviews.Infrastructure.Mongo;

// Частина 3.3 — Документ колекції processedEvents для відстеження оброблених подій у MongoDB
public sealed class ProcessedEventDocument
{
    [BsonId]
    public string Id { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}
