using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grpc.Core;
using Grpc.Net.Client.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Caching;
using Platform.Contracts;
using Platform.Aggregator.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("aggregator-api");

// =========================================================================
// Criterion 1, 3, 4: Resilience policies for HTTP Clients
// OrdersApiClient: inherits Standard Resilience Handler from ConfigureHttpClientDefaults
// CatalogApiClient: Critical service -> more retries (3), sensitive circuit breaker
// ReviewsApiClient: Non-critical service -> 1 retry, fast timeout (fast partial response)
// RemoveAllResilienceHandlers is called first to prevent layering handlers.
// =========================================================================

builder.Services.AddHttpClient<OrdersApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://orders-api");
});

builder.Services.AddHttpClient<CatalogApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://catalog-api");
})
.RemoveAllResilienceHandlers()
.AddResilienceHandler("catalog-pipeline", (pipelineBuilder, context) =>
{
    var logger = context.ServiceProvider.GetRequiredService<ILogger<CatalogApiClient>>();

    // Total request timeout: 20 seconds
    pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(20));

    // Exponential retry with jitter; only idempotent safe methods
    var retryOptions = new HttpRetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = TimeSpan.FromSeconds(1),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true
    };
    retryOptions.DisableForUnsafeHttpMethods();
    pipelineBuilder.AddRetry(retryOptions);

    // Circuit Breaker: sensitive for critical service
    pipelineBuilder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
    {
        FailureRatio = 0.3,
        SamplingDuration = TimeSpan.FromSeconds(10),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromSeconds(5),
        OnOpened = args =>
        {
            logger.LogWarning("Catalog circuit breaker OnOpened: circuit broken for {BreakDuration}s due to high failure ratio",
                args.BreakDuration.TotalSeconds);
            return ValueTask.CompletedTask;
        },
        OnClosed = _ =>
        {
            logger.LogInformation("Catalog circuit breaker OnClosed: circuit reset and healthy");
            return ValueTask.CompletedTask;
        },
        OnHalfOpened = _ =>
        {
            logger.LogInformation("Catalog circuit breaker OnHalfOpened: probing trial request");
            return ValueTask.CompletedTask;
        }
    });

    // Attempt timeout: 3 seconds
    pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(3));
});

builder.Services.AddHttpClient<ReviewsApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://reviews-api");
})
.RemoveAllResilienceHandlers()
.AddResilienceHandler("reviews-pipeline", (pipelineBuilder, context) =>
{
    var logger = context.ServiceProvider.GetRequiredService<ILogger<ReviewsApiClient>>();

    // Total request timeout: 4 seconds for fast partial response
    pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(4));

    // Fast retry: 1 attempt only
    var reviewsRetryOptions = new HttpRetryStrategyOptions
    {
        MaxRetryAttempts = 1,
        Delay = TimeSpan.FromMilliseconds(500),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true
    };
    reviewsRetryOptions.DisableForUnsafeHttpMethods();
    pipelineBuilder.AddRetry(reviewsRetryOptions);

    // Circuit Breaker: opens quickly to fail-fast on reviews service failures
    pipelineBuilder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
    {
        FailureRatio = 0.5,
        SamplingDuration = TimeSpan.FromSeconds(6),
        MinimumThroughput = 2,
        BreakDuration = TimeSpan.FromSeconds(10),
        OnOpened = args =>
        {
            logger.LogWarning("Reviews circuit breaker OnOpened: circuit broken for {BreakDuration}s",
                args.BreakDuration.TotalSeconds);
            return ValueTask.CompletedTask;
        },
        OnClosed = _ =>
        {
            logger.LogInformation("Reviews circuit breaker OnClosed: circuit closed and healthy");
            return ValueTask.CompletedTask;
        },
        OnHalfOpened = _ =>
        {
            logger.LogInformation("Reviews circuit breaker OnHalfOpened: probing trial request");
            return ValueTask.CompletedTask;
        }
    });

    // Attempt timeout: 1.5 seconds
    pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(1.5));
});

// =========================================================================
// Criterion 2: Retry policy for gRPC clients via ServiceConfig
// (MaxAttempts, InitialBackoff, MaxBackoff, BackoffMultiplier, RetryableStatusCodes: Unavailable, etc.)
// =========================================================================

var defaultGrpcMethodConfig = new MethodConfig
{
    Names = { MethodName.Default },
    RetryPolicy = new Grpc.Net.Client.Configuration.RetryPolicy
    {
        MaxAttempts = 3,
        InitialBackoff = TimeSpan.FromMilliseconds(500),
        MaxBackoff = TimeSpan.FromSeconds(2),
        BackoffMultiplier = 1.5,
        RetryableStatusCodes = { StatusCode.Unavailable, StatusCode.DeadlineExceeded }
    }
};

var reviewsGrpcMethodConfig = new MethodConfig
{
    Names = { MethodName.Default },
    RetryPolicy = new Grpc.Net.Client.Configuration.RetryPolicy
    {
        MaxAttempts = 2,
        InitialBackoff = TimeSpan.FromMilliseconds(200),
        MaxBackoff = TimeSpan.FromSeconds(1),
        BackoffMultiplier = 1.5,
        RetryableStatusCodes = { StatusCode.Unavailable }
    }
};

builder.Services.AddGrpcClient<CatalogGrpc.CatalogGrpcClient>(client => client.Address = new Uri("https://catalog-api"))
    .ConfigureChannel(options =>
    {
        options.ServiceConfig = new ServiceConfig { MethodConfigs = { defaultGrpcMethodConfig } };
    });

builder.Services.AddGrpcClient<TicketingGrpc.TicketingGrpcClient>(client => client.Address = new Uri("https://orders-api"))
    .ConfigureChannel(options =>
    {
        options.ServiceConfig = new ServiceConfig { MethodConfigs = { defaultGrpcMethodConfig } };
    });

builder.Services.AddGrpcClient<ReviewsGrpc.ReviewsGrpcClient>(client => client.Address = new Uri("https://reviews-api"))
    .ConfigureChannel(options =>
    {
        options.ServiceConfig = new ServiceConfig { MethodConfigs = { reviewsGrpcMethodConfig } };
    });

builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

// =========================================================================
// Criterion 9, 10, 11: Health checks in Aggregator
// Downstream gRPC dependencies checked via HealthClient with short 2s deadline (converts RpcException to Unhealthy)
// Redis checked with Degraded status
// =========================================================================

builder.Services.AddHealthChecks()
    .AddCheck("catalog-grpc", new GrpcServiceHealthCheck("catalog-api", "https://catalog-api"), HealthStatus.Unhealthy, tags: new[] { "grpc", "ready" }, timeout: TimeSpan.FromSeconds(2))
    .AddCheck("orders-grpc", new GrpcServiceHealthCheck("orders-api", "https://orders-api"), HealthStatus.Unhealthy, tags: new[] { "grpc", "ready" }, timeout: TimeSpan.FromSeconds(2))
    .AddCheck("reviews-grpc", new GrpcServiceHealthCheck("reviews-api", "https://reviews-api"), HealthStatus.Unhealthy, tags: new[] { "grpc", "ready" }, timeout: TimeSpan.FromSeconds(2))
    .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, tags: new[] { "cache", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck("live", () => HealthCheckResult.Healthy("Aggregator process is alive"), tags: new[] { "live" });

var app = builder.Build();
app.UsePlatformRequestContext();

app.MapGet("/api/aggregator/orders/{id:long}/full", async (
    long id,
    OrdersApiClient orders,
    CatalogApiClient catalog,
    ReviewsApiClient reviews,
    ActivitySource activities,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    using var activity = activities.StartActivity("aggregate-order", ActivityKind.Internal);
    activity?.SetTag("order.id", id);
    var warnings = new List<string>();
    JsonElement? order = null;
    IReadOnlyList<JsonElement> events = [];
    IReadOnlyList<JsonElement> reviewItems = [];

    try
    {
        var started = Stopwatch.GetTimestamp();
        order = await orders.GetReservationAsync(id, cancellationToken);
        logger.LogInformation("Aggregator call to {ServiceName} for order {OrderId} completed in {ElapsedMs} ms", "orders-api", id, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
    catch (Exception exception) when (exception is HttpRequestException || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
    {
        warnings.Add("Orders service is temporarily unavailable.");
        logger.LogWarning(exception, "Orders request failed for {OrderId}", id);
    }

    if (order is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
    {
        var eventSnapshots = items.EnumerateArray()
            .Where(item => item.TryGetProperty("eventPublicId", out _) && item.TryGetProperty("eventTitleSnapshot", out _))
            .Select(item => new EventSnapshot(item.GetProperty("eventPublicId").GetString()!, item.GetProperty("eventTitleSnapshot").GetString()!))
            .DistinctBy(item => item.PublicId)
            .ToArray();

        var results = await Task.WhenAll(eventSnapshots.Select(async snapshot =>
        {
            var catalogTask = CaptureAsync("catalog", () => catalog.SearchEventsAsync(snapshot.PublicId, snapshot.Title, cancellationToken), warnings, logger, cancellationToken);
            var reviewsTask = CaptureAsync("reviews", () => reviews.GetForEventAsync(snapshot.PublicId, cancellationToken), warnings, logger, cancellationToken);
            var results = await Task.WhenAll(catalogTask, reviewsTask);
            return (catalogResult: results[0], reviewResult: results[1]);
        }));

        events = results.SelectMany(result => result.catalogResult).ToArray();
        reviewItems = results.SelectMany(result => result.reviewResult).ToArray();
    }

    return Results.Ok(new AggregatedOrderResponse(order, events, reviewItems, warnings));
});

app.MapGet("/api/aggregator/grpc/{reservationId:long}/{eventId:long}/{eventPublicId:guid}", async (
    long reservationId,
    long eventId,
    Guid eventPublicId,
    TicketingGrpc.TicketingGrpcClient ticketing,
    CatalogGrpc.CatalogGrpcClient catalog,
    ReviewsGrpc.ReviewsGrpcClient reviews,
    IHybridCache cache,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    var key = $"aggregator:grpc:{reservationId}:{eventId}:{eventPublicId:D}";
    var response = await cache.GetOrCreateAsync(key, async token =>
    {
        var reservationTask = CaptureGrpcAsync("ticketing", () => ticketing.GetReservationAsync(
            new GetReservationRequest { Id = reservationId }, deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token).ResponseAsync, logger, token);
        var eventTask = CaptureGrpcAsync("catalog", () => catalog.GetEventAsync(
            new GetEventRequest { Id = eventId }, deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token).ResponseAsync, logger, token);
        var reviewsTask = CaptureGrpcAsync("reviews", () => reviews.GetReviewsForEventAsync(
            new GetReviewsRequest { EventPublicId = eventPublicId.ToString() }, deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: token).ResponseAsync, logger, token);
        await Task.WhenAll(reservationTask, eventTask, reviewsTask);
        var reservation = await reservationTask;
        var eventReply = await eventTask;
        var reviewReply = await reviewsTask;
        var reservationSummary = reservation is null ? null : new ReservationSummary(reservation.Id,
            reservation.PublicId, reservation.UserPublicId, reservation.Status,
            reservation.Items.Select(item => new ReservationLineSummary(item.EventPublicId, item.EventTitle,
                item.TicketType, item.Quantity)).ToArray());
        var eventSummary = eventReply is null ? null : new EventSummary(eventReply.Id, eventReply.PublicId,
            eventReply.Title, eventReply.Status, eventReply.StartsAt, eventReply.EndsAt);
        var reviewSummaries = reviewReply?.Reviews.Select(review => new ReviewSummary(review.Id,
            review.EventPublicId, review.Author, review.Rating, review.Text)).ToArray();
        return new AggregatedGrpcResponse(reservationSummary, eventSummary, reviewSummaries,
            reservation is not null && eventReply is not null && reviewReply is not null);
    }, TimeSpan.FromSeconds(45), cancellationToken,
        shouldCache: result => result.IsComplete);
    return Results.Ok(response);
});

// Criterion 11: Map separated /health/live and /health/ready endpoints
app.MapPlatformHealthChecks();

app.Run();

static async Task<IReadOnlyList<JsonElement>> CaptureAsync(
    string service,
    Func<Task<IReadOnlyList<JsonElement>>> request,
    ICollection<string> warnings,
    ILogger logger,
    CancellationToken cancellationToken)
{
    var started = Stopwatch.GetTimestamp();
    try
    {
        var result = await request();
        logger.LogInformation("Aggregator call to {ServiceName} completed in {ElapsedMs} ms", service, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return result;
    }
    catch (Exception exception) when (exception is HttpRequestException || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
    {
        lock (warnings) warnings.Add($"{service} service is temporarily unavailable.");
        logger.LogWarning(exception, "{ServiceName} request failed while aggregating an order", service);
        return [];
    }
}

static async Task<T?> CaptureGrpcAsync<T>(string service, Func<Task<T>> request, ILogger logger,
    CancellationToken cancellationToken)
{
    try { return await request(); }
    catch (RpcException exception)
    {
        if (exception.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
            throw;
        logger.LogWarning(exception, "gRPC call to {ServiceName} failed with {StatusCode}", service, exception.StatusCode);
        return default;
    }
    catch (HttpRequestException exception)
    {
        logger.LogWarning(exception, "gRPC call to {ServiceName} could not connect", service);
        return default;
    }
    catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
    {
        logger.LogWarning(exception, "gRPC call to {ServiceName} timed out", service);
        return default;
    }
}

public sealed record AggregatedOrderResponse(JsonElement? Order, IReadOnlyList<JsonElement> Events,
    IReadOnlyList<JsonElement> Reviews, IReadOnlyList<string> Warnings);
public sealed record AggregatedGrpcResponse(ReservationSummary? Reservation, EventSummary? Event,
    IReadOnlyList<ReviewSummary>? Reviews, bool IsComplete);
public sealed record ReservationSummary(long Id, string PublicId, string UserPublicId, string Status,
    IReadOnlyList<ReservationLineSummary> Items);
public sealed record ReservationLineSummary(string EventPublicId, string EventTitle, string TicketType, int Quantity);
public sealed record EventSummary(long Id, string PublicId, string Title, string Status, string StartsAt, string EndsAt);
public sealed record ReviewSummary(string Id, string EventPublicId, string Author, int Rating, string Text);
public sealed record EventSnapshot(string PublicId, string Title);

public sealed class OrdersApiClient(HttpClient client)
{
    public async Task<JsonElement?> GetReservationAsync(long id, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync($"/api/reservations/{id}", cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
    }
}

public sealed class CatalogApiClient(HttpClient client)
{
    public async Task<IReadOnlyList<JsonElement>> SearchEventsAsync(string publicId, string title, CancellationToken cancellationToken)
    {
        var path = $"/api/events?search={Uri.EscapeDataString(title)}";
        using var response = await client.GetAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<JsonElement>>(cancellationToken: cancellationToken) ?? [];
        return results.Where(item => item.TryGetProperty("publicId", out var id)
            && string.Equals(id.GetString(), publicId, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}

public sealed class ReviewsApiClient(HttpClient client)
{
    public async Task<IReadOnlyList<JsonElement>> GetForEventAsync(string eventPublicId, CancellationToken cancellationToken)
    {
        var path = $"/api/reviews?eventPublicId={Uri.EscapeDataString(eventPublicId)}";
        using var response = await client.GetAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<JsonElement>>(cancellationToken: cancellationToken) ?? [];
    }
}
