using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Platform.Aggregator.HealthChecks;

/// <summary>
/// Criterion 9: Redis health check returning Degraded status on failure.
/// </summary>
public sealed class RedisHealthCheck(IDistributedCache distributedCache) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var testKey = "__health_check_redis__";
            await distributedCache.GetAsync(testKey, timeoutCts.Token);
            return HealthCheckResult.Healthy("Redis cache is healthy.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Degraded("Redis cache is unavailable in Aggregator; degraded mode active.", exception);
        }
    }
}
