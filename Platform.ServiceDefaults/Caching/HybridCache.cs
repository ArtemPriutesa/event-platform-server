using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Platform.ServiceDefaults.Caching;

public sealed class HybridCache : IHybridCache, IDisposable
{
    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxLocalLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RedisCooldown = TimeSpan.FromSeconds(15);
    private static readonly RedisChannel InvalidationChannel = RedisChannel.Literal("platform:cache:invalidate");

    private readonly IMemoryCache _memory;
    private readonly IDistributedCache _distributed;
    private readonly CacheTelemetry _telemetry;
    private readonly ILogger<HybridCache> _logger;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new(StringComparer.Ordinal);
    private long _redisRetryAfterTicks;

    public HybridCache(
        IMemoryCache memory,
        IDistributedCache distributed,
        CacheTelemetry telemetry,
        ILogger<HybridCache> logger,
        IConnectionMultiplexer? redis = null)
    {
        _memory = memory;
        _distributed = distributed;
        _telemetry = telemetry;
        _logger = logger;
        _redis = redis;

        if (_redis is not null)
        {
            try
            {
                _redis.GetSubscriber().Subscribe(InvalidationChannel, (_, key) =>
                {
                    if (!key.IsNullOrEmpty)
                    {
                        _memory.Remove(key.ToString());
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to subscribe to Redis L1 cache invalidation channel; running with local L1 TTL only.");
            }
        }
    }

    public async Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory,
        TimeSpan? lifetime = null, CancellationToken cancellationToken = default,
        Func<T, bool>? shouldCache = null)
    {
        var ttl = lifetime ?? DefaultLifetime;
        if (_memory.TryGetValue(key, out T? local) && local is not null)
        {
            _telemetry.Hit("L1");
            _logger.LogInformation("Cache hit at {CacheLevel} for {CacheKey}", "L1", key);
            return local;
        }

        var keyLock = _keyLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken);
        try
        {
            if (_memory.TryGetValue(key, out local) && local is not null)
            {
                _telemetry.Hit("L1");
                _logger.LogInformation("Cache hit at {CacheLevel} for {CacheKey}", "L1", key);
                return local;
            }

            if (IsRedisAvailable())
            {
                try
                {
                    var bytes = await _distributed.GetAsync(key, cancellationToken);
                    if (bytes is { Length: > 0 })
                    {
                        var cached = JsonSerializer.Deserialize<T>(bytes);
                        if (cached is not null)
                        {
                            _telemetry.Hit("L2");
                            _logger.LogInformation("Cache hit at {CacheLevel} for {CacheKey}", "L2", key);
                            _memory.Set(key, cached, CreateLocalOptions(ttl));
                            return cached;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    MarkRedisUnavailable();
                    _logger.LogWarning(exception, "Redis cache read failed for {CacheKey}; loading from the source", key);
                }
            }

            _telemetry.Miss();
            _logger.LogInformation("Cache miss for {CacheKey}; loading from the source", key);
            var value = await factory(cancellationToken);
            if (value is null || (shouldCache is not null && !shouldCache(value)))
            {
                _logger.LogInformation("Skipping cache write for {CacheKey} because the response is null or incomplete", key);
                return value;
            }

            _memory.Set(key, value, CreateLocalOptions(ttl));
            if (IsRedisAvailable())
            {
                try
                {
                    await _distributed.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(value),
                        new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    MarkRedisUnavailable();
                    _logger.LogWarning(exception, "Redis cache write failed for {CacheKey}", key);
                }
            }

            return value;
        }
        finally
        {
            keyLock.Release();
        }
    }

    private static MemoryCacheEntryOptions CreateLocalOptions(TimeSpan requestedTtl)
    {
        var effectiveLocalTtl = requestedTtl < MaxLocalLifetime ? requestedTtl : MaxLocalLifetime;
        if (effectiveLocalTtl <= TimeSpan.Zero)
        {
            effectiveLocalTtl = TimeSpan.FromSeconds(1);
        }

        var sliding = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(15).Ticks, effectiveLocalTtl.Ticks));
        return new MemoryCacheEntryOptions()
            .SetSize(1)
            .SetSlidingExpiration(sliding)
            .SetAbsoluteExpiration(effectiveLocalTtl);
    }

    public async Task RemoveAsync(string key, string reason, CancellationToken cancellationToken = default)
    {
        _memory.Remove(key);
        if (IsRedisAvailable())
        {
            try
            {
                using var unlinkCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _distributed.RemoveAsync(key, unlinkCts.Token);

                if (_redis is not null)
                {
                    await _redis.GetSubscriber().PublishAsync(InvalidationChannel, key, CommandFlags.FireAndForget);
                }
            }
            catch (Exception exception)
            {
                MarkRedisUnavailable();
                _logger.LogWarning(exception, "Redis cache invalidation failed for {CacheKey}; reason: {Reason}", key, reason);
            }
        }

        _logger.LogInformation("Cache invalidated for {CacheKey}; reason: {Reason}", key, reason);
    }

    private bool IsRedisAvailable()
        => DateTimeOffset.UtcNow.UtcTicks >= Interlocked.Read(ref _redisRetryAfterTicks);

    private void MarkRedisUnavailable()
        => Interlocked.Exchange(ref _redisRetryAfterTicks, DateTimeOffset.UtcNow.Add(RedisCooldown).UtcTicks);

    public void Dispose()
    {
        foreach (var entry in _keyLocks.Values)
        {
            entry.Dispose();
        }

        _keyLocks.Clear();
    }
}
