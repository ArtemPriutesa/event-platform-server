using MongoDB.Bson;
using MongoDB.Driver;
using Reviews.Application.Abstractions;
using Reviews.Domain.Entities;
using Reviews.Domain.Exceptions;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Infrastructure.Repositories;

public sealed class ReviewRepository(MongoDbContext context) : IReviewRepository
{
    public async Task AddAsync(Review review, CancellationToken cancellationToken)
    {
        try { await context.Reviews.InsertOneAsync(review, cancellationToken: cancellationToken); }
        catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        { throw new ConflictException("A review already exists for this user and event or ticket."); }
    }

    public async Task<Review?> GetByIdAsync(ObjectId id, CancellationToken cancellationToken)
        => await context.Reviews.Find(x => x.Id == id).FirstOrDefaultAsync(cancellationToken);

    public async Task ReplaceAsync(Review review, long expectedVersion, CancellationToken cancellationToken)
    {
        var result = await context.Reviews.ReplaceOneAsync(
            x => x.Id == review.Id && x.Version == expectedVersion,
            review,
            cancellationToken: cancellationToken);
        if (result.MatchedCount == 0)
            throw new ConflictException("The review has changed since it was read. Reload it and retry.");
    }

    public async Task DeleteAsync(ObjectId id, long expectedVersion, CancellationToken cancellationToken)
    {
        var result = await context.Reviews.DeleteOneAsync(
            x => x.Id == id && x.Version == expectedVersion, cancellationToken);
        if (result.DeletedCount > 0) return;
        var exists = await context.Reviews.Find(x => x.Id == id).AnyAsync(cancellationToken);
        if (!exists) throw new NotFoundException($"Review '{id}' was not found.");
        throw new ConflictException("The review has changed since it was read. Reload it and retry.");
    }

    // Частина 3.4 — Оновлення назви товару/події в усіх відгуках (UpdateMany)
    public async Task<long> UpdateEventTitleSnapshotAsync(string eventPublicId, string newTitle, CancellationToken cancellationToken = default)
    {
        var normalizedId = Guid.TryParse(eventPublicId.Trim(), out var guid) ? guid.ToString("D") : eventPublicId.Trim();
        var filter = Builders<Review>.Filter.In(
            x => x.EventPublicId,
            [normalizedId, normalizedId.ToUpperInvariant()]);
        var update = Builders<Review>.Update
            .Set(x => x.EventTitleSnapshot, newTitle)
            .Set(x => x.UpdatedAt, DateTime.UtcNow)
            .Inc(x => x.Version, 1);

        var result = await context.Reviews.UpdateManyAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount;
    }
}
