using MongoDB.Driver;
using Reviews.Domain.Entities;
using Reviews.Domain.ValueObjects;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Infrastructure.Seeding;

public sealed class ReviewDataSeeder(MongoDbContext context)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        var reviews = new[]
        {
            new Review("a1000000-0000-4000-8000-000000000001", "Demo Concert",
                "d4000000-0000-4000-8000-000000000001", "b2000000-0000-4000-8000-000000000001",
                new Author("Demo Attendee", "https://example.invalid/avatars/demo.png"), 5,
                "Great live music and a welcoming venue.",
                ["https://example.invalid/events/demo/stage.jpg"], "f6000000-0000-4000-8000-000000000001"),
            new Review("a1000000-0000-4000-8000-000000000001", "Demo Concert",
                "d4000000-0000-4000-8000-000000000002", "b2000000-0000-4000-8000-000000000002",
                new Author("Another Attendee"), 4, "Excellent performance.")
        };
        reviews[0].AddComment(new Author("Event Organizer"), "Thank you for coming!");

        foreach (var review in reviews)
        {
            try
            {
                await context.Reviews.InsertOneAsync(review, cancellationToken: cancellationToken);
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // Already seeded by another replica or previous boot.
            }
        }
    }
}
