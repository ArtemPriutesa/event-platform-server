using MongoDB.Bson;
using MongoDB.Driver;
using Reviews.Application.Abstractions;
using Reviews.Domain.Entities;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Infrastructure.Repositories;

public sealed class ReviewQueries(MongoDbContext context) : IReviewQueries
{
    public async Task<ReviewDto?> GetByIdAsync(ObjectId id, CancellationToken cancellationToken)
    {
        var review = await context.Reviews.Find(x => x.Id == id).FirstOrDefaultAsync(cancellationToken);
        return review is null ? null : ToDto(review);
    }

    public async Task<IReadOnlyList<ReviewDto>> GetListAsync(ReviewListFilter filter, CancellationToken cancellationToken)
    {
        var builder = Builders<Review>.Filter;
        var criteria = new List<FilterDefinition<Review>>();
        if (!string.IsNullOrWhiteSpace(filter.EventPublicId))
            criteria.Add(builder.Eq(x => x.EventPublicId, NormalizeId(filter.EventPublicId)));
        if (!string.IsNullOrWhiteSpace(filter.Search))
            criteria.Add(builder.Text(filter.Search));

        var query = context.Reviews.Aggregate().Match(criteria.Count == 0 ? builder.Empty : builder.And(criteria));
        var items = await query.SortByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((filter.Page - 1) * filter.PageSize).Limit(filter.PageSize)
            .ToListAsync(cancellationToken);
        return items.Select(ToDto).ToArray();
    }

    public Task<bool> ExistsForUserAndEventAsync(string userPublicId, string eventPublicId,
        CancellationToken cancellationToken)
    {
        var normalizedUserId = NormalizeId(userPublicId);
        var normalizedEventId = NormalizeId(eventPublicId);
        return context.Reviews.Find(x => x.UserPublicId == normalizedUserId && x.EventPublicId == normalizedEventId)
            .AnyAsync(cancellationToken);
    }

    private static string NormalizeId(string value)
        => Guid.TryParse(value.Trim(), out var guid) ? guid.ToString("D") : value.Trim();

    private static ReviewDto ToDto(Review review)
        => new(
            review.Id.ToString(), review.EventPublicId, review.EventTitleSnapshot,
            review.TicketPublicId, review.UserPublicId, review.Author.DisplayName,
            review.Author.AvatarUrl, review.Author.Email?.Value,
            review.Rating, review.Text, review.Photos.ToArray(),
            review.Comments.Select(comment => new ReviewCommentDto(comment.Author.DisplayName,
                comment.Author.AvatarUrl, comment.Text, comment.CreatedAt)).ToArray(),
            review.DiscussionId, review.CreatedAt, review.UpdatedAt, review.Version);
}
