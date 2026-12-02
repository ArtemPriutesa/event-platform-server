using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authentication;
using Platform.ServiceDefaults.Caching;
using Platform.ServiceDefaults.Metrics;
using Xunit;

namespace Ticketing.Tests;

public sealed class PlatformServiceDefaultsTests
{
    private static string CreateUnsignedJwt(string headerJson, string payloadJson)
    {
        static string Base64Url(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        return $"{Base64Url(headerJson)}.{Base64Url(payloadJson)}.sig";
    }

    [Fact]
    public void SelectScheme_Rs256WithoutIssuer_DoesNotThrowAndFallsBackWhenIdentityServerMissing()
    {
        var token = CreateUnsignedJwt("{\"alg\":\"RS256\",\"typ\":\"JWT\"}", "{\"sub\":\"123\"}");

        var schemeWithoutIdp = PlatformAuthentication.SelectScheme(
            $"Bearer {token}",
            hasIdentityServer: false,
            keycloakAuthority: "http://localhost:8080/realms/event-platform");
        var schemeWithIdp = PlatformAuthentication.SelectScheme(
            $"Bearer {token}",
            hasIdentityServer: true,
            keycloakAuthority: "http://localhost:8080/realms/event-platform");

        Assert.Equal("auth-api", schemeWithoutIdp);
        Assert.Equal("identity-server", schemeWithIdp);
    }

    [Fact]
    public void SelectScheme_SelectsKeycloakAndAuthApiCorrectly()
    {
        var keycloakToken = CreateUnsignedJwt(
            "{\"alg\":\"RS256\",\"typ\":\"JWT\"}",
            "{\"iss\":\"http://localhost:8080/realms/event-platform/\"}");
        var hs256Token = CreateUnsignedJwt(
            "{\"alg\":\"HS256\",\"typ\":\"JWT\"}",
            "{\"iss\":\"EventPlatform.Auth\"}");

        Assert.Equal("keycloak", PlatformAuthentication.SelectScheme(
            $"Bearer {keycloakToken}",
            hasIdentityServer: true,
            keycloakAuthority: "http://localhost:8080/realms/event-platform"));
        Assert.Equal("auth-api", PlatformAuthentication.SelectScheme(
            $"Bearer {hs256Token}",
            hasIdentityServer: true,
            keycloakAuthority: "http://localhost:8080/realms/event-platform"));
    }

    [Fact]
    public void CorrelationIdValidation_RejectsControlCharsAndLongValues()
    {
        Assert.True(CorrelationIdMiddleware.IsValidCorrelationId("corr-123456"));
        Assert.False(CorrelationIdMiddleware.IsValidCorrelationId(""));
        Assert.False(CorrelationIdMiddleware.IsValidCorrelationId("abc\r\nX-Injected: 1"));
        Assert.False(CorrelationIdMiddleware.IsValidCorrelationId(new string('a', 129)));
    }

    [Fact]
    public async Task HybridCache_CoalescesConcurrentRequests_PreventsStampede()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var distributed = new InMemoryDistributedCache();
        using var cache = new HybridCache(memory, distributed, new CacheTelemetry(), NullLogger<HybridCache>.Instance);

        var factoryCalls = 0;
        var tasks = Enumerable.Range(0, 20).Select(_ =>
            cache.GetOrCreateAsync("stampede:key", async ct =>
            {
                Interlocked.Increment(ref factoryCalls);
                await Task.Delay(50, ct);
                return "computed-value";
            }));

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, factoryCalls);
        Assert.All(results, value => Assert.Equal("computed-value", value));
    }

    [Fact]
    public async Task HybridCache_DoesNotCacheNullValuesInL1OrL2()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var distributed = new InMemoryDistributedCache();
        using var cache = new HybridCache(memory, distributed, new CacheTelemetry(), NullLogger<HybridCache>.Instance);

        var result = await cache.GetOrCreateAsync<string?>("missing:entity", _ => Task.FromResult<string?>(null));

        Assert.Null(result);
        Assert.False(memory.TryGetValue("missing:entity", out _));
        Assert.Equal(0, distributed.SetCalls);
    }

    [Fact]
    public async Task HybridCache_RedisFailure_DegradesGracefullyAndTripsCooldown()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var failingRedis = new FailingDistributedCache();
        using var cache = new HybridCache(memory, failingRedis, new CacheTelemetry(), NullLogger<HybridCache>.Instance);

        var first = await cache.GetOrCreateAsync("key:1", _ => Task.FromResult("db-val-1"));
        var second = await cache.GetOrCreateAsync("key:2", _ => Task.FromResult("db-val-2"));

        Assert.Equal("db-val-1", first);
        Assert.Equal("db-val-2", second);
        Assert.Equal(1, failingRedis.GetCalls);
        Assert.Equal(0, failingRedis.SetCalls);
    }

    [Fact]
    public void BusinessMetrics_DecrementNeverGoesNegative()
    {
        using var factory = new TestMeterFactory();
        using var metrics = new BusinessMetrics(factory);
        using var listener = new MeterListener();
        long observed = -1;
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "eventplatform.reservations.active")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => observed = value);
        listener.Start();

        metrics.RecordReservationConfirmed();
        metrics.RecordReservationCancelled();
        listener.RecordObservableInstruments();

        Assert.Equal(0, observed);
    }

    private sealed class InMemoryDistributedCache : IDistributedCache
    {
        private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);
        public int SetCalls { get; private set; }

        public byte[]? Get(string key) => _store.TryGetValue(key, out var val) ? val : null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) => _store.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) { Remove(key); return Task.CompletedTask; }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { SetCalls++; _store[key] = value; }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingDistributedCache : IDistributedCache
    {
        public int GetCalls { get; private set; }
        public int SetCalls { get; private set; }

        public byte[]? Get(string key) { GetCalls++; throw new InvalidOperationException("Redis down"); }
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) { GetCalls++; return Task.FromException<byte[]?>(new InvalidOperationException("Redis down")); }
        public void Refresh(string key) => throw new InvalidOperationException("Redis down");
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.FromException(new InvalidOperationException("Redis down"));
        public void Remove(string key) => throw new InvalidOperationException("Redis down");
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.FromException(new InvalidOperationException("Redis down"));
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { SetCalls++; throw new InvalidOperationException("Redis down"); }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) { SetCalls++; return Task.FromException(new InvalidOperationException("Redis down")); }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];
        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }
        public void Dispose()
        {
            foreach (var meter in _meters) meter.Dispose();
        }
    }
}
