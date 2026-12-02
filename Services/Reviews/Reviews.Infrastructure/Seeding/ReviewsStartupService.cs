using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Infrastructure.Seeding;

public sealed class ReviewsStartupService(
    MongoDbContext context,
    ReviewDataSeeder seeder,
    IHostEnvironment environment,
    ILogger<ReviewsStartupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoffSeconds = 2;
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                var reviews = context.Reviews;
                await reviews.Indexes.CreateManyAsync(
                [
                    new CreateIndexModel<Reviews.Domain.Entities.Review>(
                        Builders<Reviews.Domain.Entities.Review>.IndexKeys.Ascending(x => x.EventPublicId)
                            .Descending(x => x.CreatedAt), new CreateIndexOptions { Name = "eventPublicId_1_createdAt_-1" }),
                    new CreateIndexModel<Reviews.Domain.Entities.Review>(
                        Builders<Reviews.Domain.Entities.Review>.IndexKeys.Text(x => x.Text),
                        new CreateIndexOptions { Name = "review_text" }),
                    new CreateIndexModel<Reviews.Domain.Entities.Review>(
                        Builders<Reviews.Domain.Entities.Review>.IndexKeys.Ascending(x => x.EventPublicId)
                            .Ascending(x => x.UserPublicId), new CreateIndexOptions { Name = "eventPublicId_1_userPublicId_1", Unique = true }),
                    new CreateIndexModel<Reviews.Domain.Entities.Review>(
                        Builders<Reviews.Domain.Entities.Review>.IndexKeys.Ascending(x => x.TicketPublicId),
                        new CreateIndexOptions { Name = "ticketPublicId_1", Unique = true })
                ], stoppingToken);

                await context.ProcessedEvents.Indexes.CreateOneAsync(
                    new CreateIndexModel<ProcessedEventDocument>(
                        Builders<ProcessedEventDocument>.IndexKeys.Ascending(x => x.ProcessedAt),
                        new CreateIndexOptions
                        {
                            Name = "processedAt_ttl_30d",
                            ExpireAfter = TimeSpan.FromDays(30)
                        }),
                    cancellationToken: stoppingToken);

                if (environment.IsDevelopment())
                {
                    await seeder.SeedAsync(stoppingToken);
                }

                logger.LogInformation("Reviews MongoDB indexes initialized on attempt {Attempt}.", attempt);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "MongoDB initialization attempt {Attempt} failed; retrying in {DelaySeconds}s",
                    attempt, backoffSeconds);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                backoffSeconds = Math.Min(backoffSeconds * 2, 30);
            }
        }
    }
}
