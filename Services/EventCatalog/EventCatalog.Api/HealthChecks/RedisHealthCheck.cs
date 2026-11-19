using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EventCatalog.Api.HealthChecks;

/// <summary>
/// Criterion 9: Redis health check returning Degraded status on failure (cache is optional).
/// Tags: cache, ready; Timeout: 5 seconds.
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
            // Redis cache failure MUST return Degraded, not Unhealthy
            return HealthCheckResult.Degraded("Redis cache is unavailable; running in degraded mode with direct DB access.", exception);
        }
    }
}
