using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace Ticketing.Bll.Caching;

/// <summary>
/// Criterion 5: Graceful degradation for Redis cache.
/// Cache operations are wrapped in try/catch; any Redis failure is logged as a Warning
/// and does NOT fail the request — the service seamlessly falls back to reading from the database.
/// </summary>
public interface ITicketingCacheService
{
    Task<T?> GetOrSetAsync<T>(string key, Func<Task<T>> databaseQuery, TimeSpan? ttl = null, CancellationToken cancellationToken = default);
    Task InvalidateAsync(string key, CancellationToken cancellationToken = default);
}

public sealed class TicketingCacheService(IDistributedCache cache, ILogger<TicketingCacheService> logger) : ITicketingCacheService
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(2);

    public async Task<T?> GetOrSetAsync<T>(string key, Func<Task<T>> databaseQuery, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        // 1. Attempt reading from Redis cache with graceful degradation
        try
        {
            var cachedBytes = await cache.GetAsync(key, cancellationToken);
            if (cachedBytes is { Length: > 0 })
            {
                var cachedItem = JsonSerializer.Deserialize<T>(cachedBytes);
                if (cachedItem is not null)
                {
                    logger.LogInformation("Redis cache hit for key: {CacheKey}", key);
                    return cachedItem;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Redis error is logged as Warning and does not fail the request
            logger.LogWarning(exception, "Redis cache read failed for key {CacheKey}; falling back to database query (graceful degradation)", key);
        }

        // 2. Fetch directly from database
        var dbResult = await databaseQuery();
        if (dbResult is null)
            return default;

        // 3. Attempt writing back to Redis cache with graceful degradation
        try
        {
            var serialized = JsonSerializer.SerializeToUtf8Bytes(dbResult);
            await cache.SetAsync(key, serialized, new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ttl ?? DefaultTtl
            }, cancellationToken);
            logger.LogInformation("Redis cache populated for key: {CacheKey}", key);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Redis write failure is logged as Warning and ignored
            logger.LogWarning(exception, "Redis cache write failed for key {CacheKey}; proceeding without cache", key);
        }

        return dbResult;
    }

    public async Task InvalidateAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await cache.RemoveAsync(key, cancellationToken);
            logger.LogInformation("Redis cache invalidated for key: {CacheKey}", key);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Redis cache invalidation failed for key {CacheKey}", key);
        }
    }
}
