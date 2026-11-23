using MongoDB.Driver;
using Reviews.Application.Abstractions;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Infrastructure.Repositories;

// Частина 3.3 — Реалізація репозиторію оброблених подій у MongoDB
public sealed class MongoProcessedEventsRepository(MongoDbContext context) : IProcessedEventsRepository
{
    public async Task<bool> TryAddAsync(Guid eventId, string eventType, CancellationToken ct = default)
    {
        var doc = new ProcessedEventDocument
        {
            Id = eventId.ToString(),
            EventType = eventType,
            ProcessedAt = DateTime.UtcNow
        };

        try
        {
            await context.ProcessedEvents.InsertOneAsync(doc, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public async Task<bool> HasBeenProcessedAsync(Guid eventId, CancellationToken ct = default)
    {
        var idStr = eventId.ToString();
        return await context.ProcessedEvents.Find(x => x.Id == idStr).AnyAsync(ct);
    }
}
