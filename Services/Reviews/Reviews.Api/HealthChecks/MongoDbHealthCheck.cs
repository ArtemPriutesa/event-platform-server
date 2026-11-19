using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using Reviews.Infrastructure.Mongo;

namespace Reviews.Api.HealthChecks;

/// <summary>
/// Criterion 8: Lightweight MongoDB health check running "ping".
/// Tags: database, ready; Timeout: 5 seconds.
/// </summary>
public sealed class MongoDbHealthCheck(MongoDbContext mongoContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            await mongoContext.Database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: timeoutCts.Token);
            return HealthCheckResult.Healthy("MongoDB connection is healthy.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("MongoDB health check ping failed.", exception);
        }
    }
}
