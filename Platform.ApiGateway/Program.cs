using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.ServiceDiscovery.Yarp;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authentication;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("api-gateway");
builder.Services.AddProblemDetails();

builder.Services.AddPlatformAuthentication(builder.Configuration, builder.Environment);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Authenticated", policy => policy.RequireAuthenticatedUser());
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:3000", "http://localhost:5000", "https://localhost:5001", "http://localhost:8080", "http://localhost:8081"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("PlatformCors", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(origin =>
                allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback));
        }
        else
        {
            policy.WithOrigins(allowedOrigins);
        }

        policy.AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth-limit", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var defaultRequestConfig = new ForwarderRequestConfig
{
    ActivityTimeout = TimeSpan.FromSeconds(30)
};

ClusterConfig CreateCluster(string clusterId, string destinationKey, string address) => new()
{
    ClusterId = clusterId,
    HttpRequest = defaultRequestConfig,
    Destinations = new Dictionary<string, DestinationConfig>
    {
        [destinationKey] = new() { Address = address }
    }
};

builder.Services.AddReverseProxy()
    .AddServiceDiscoveryDestinationResolver()
    .LoadFromMemory(
    [
        new RouteConfig
        {
            RouteId = "identity-server",
            ClusterId = "identity-server",
            Order = -30,
            AuthorizationPolicy = "Anonymous",
            RateLimiterPolicy = "auth-limit",
            Match = new RouteMatch { Path = "/identity/{**catch-all}" },
            Transforms = [new Dictionary<string, string> { ["PathRemovePrefix"] = "/identity" }]
        },
        new RouteConfig
        {
            RouteId = "auth-public",
            ClusterId = "auth-api",
            Order = -20,
            AuthorizationPolicy = "Anonymous",
            RateLimiterPolicy = "auth-limit",
            Match = new RouteMatch { Path = "/auth/{action:regex(^(register|login|refresh-token|verify-email|resend-verification|forgot-password|reset-password)$)}" }
        },
        new RouteConfig
        {
            RouteId = "auth-protected",
            ClusterId = "auth-api",
            Order = -10,
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/auth/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "users",
            ClusterId = "auth-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/users/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "payments-api-prefix",
            ClusterId = "payments-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/payments/{**catch-all}" },
            Transforms = [new Dictionary<string, string> { ["PathRemovePrefix"] = "/api" }]
        },
        new RouteConfig
        {
            RouteId = "payments",
            ClusterId = "payments-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/payments/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "catalog",
            ClusterId = "catalog-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/catalog/{**catch-all}" },
            Transforms =
            [
                new Dictionary<string, string> { ["PathRemovePrefix"] = "/api/catalog" },
                new Dictionary<string, string> { ["PathPrefix"] = "/api" }
            ]
        },
        new RouteConfig
        {
            RouteId = "events-direct",
            ClusterId = "catalog-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/events/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "orders-subresources",
            ClusterId = "orders-api",
            Order = -5,
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/orders/{resource:regex(^(reservations|ticket-types|tickets|orders)$)}/{**catch-all}" },
            Transforms =
            [
                new Dictionary<string, string> { ["PathRemovePrefix"] = "/api/orders" },
                new Dictionary<string, string> { ["PathPrefix"] = "/api" }
            ]
        },
        new RouteConfig
        {
            RouteId = "orders-direct",
            ClusterId = "orders-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/orders/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "reservations-direct",
            ClusterId = "orders-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/reservations/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "ticket-types-direct",
            ClusterId = "orders-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/ticket-types/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "tickets-direct",
            ClusterId = "orders-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/tickets/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "reviews",
            ClusterId = "reviews-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/reviews/{**catch-all}" }
        },
        new RouteConfig
        {
            RouteId = "aggregator",
            ClusterId = "aggregator-api",
            Order = -10,
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/aggregator/{**catch-all}" }
        }
    ],
    [
        CreateCluster("auth-api", "auth", "https+http://auth-api"),
        CreateCluster("identity-server", "identity", "https+http://identity-server"),
        CreateCluster("payments-api", "payments", "https+http://payments-api"),
        CreateCluster("catalog-api", "catalog", "https+http://catalog-api"),
        CreateCluster("orders-api", "orders", "https+http://orders-api"),
        CreateCluster("reviews-api", "reviews", "https+http://reviews-api"),
        CreateCluster("aggregator-api", "aggregator", "https+http://aggregator-api")
    ])
    .AddTransforms(builderContext =>
    {
        builderContext.AddRequestTransform(transformContext =>
        {
            transformContext.ProxyRequest.Headers.Remove("X-User-Id");
            var userId = transformContext.HttpContext.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? transformContext.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                transformContext.ProxyRequest.Headers.TryAddWithoutValidation("X-User-Id", userId);
            }
            return ValueTask.CompletedTask;
        });
    });

builder.Services.AddHealthChecks()
    .AddCheck("live", () => HealthCheckResult.Healthy("API Gateway is healthy"), tags: ["live", "ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UsePlatformRequestContext();
app.UseCors("PlatformCors");
app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    try { await next(); }
    finally
    {
        var route = context.GetEndpoint()?.DisplayName ?? "unmatched";
        if (context.Response.StatusCode is StatusCodes.Status502BadGateway
            or StatusCodes.Status503ServiceUnavailable
            or StatusCodes.Status504GatewayTimeout)
            app.Logger.LogWarning("Gateway destination unavailable: {Method} {Path} via {Route} -> {StatusCode} in {ElapsedMs} ms from {RemoteIp}", context.Request.Method, context.Request.Path, route, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.Connection.RemoteIpAddress?.ToString());
        else if (context.Response.StatusCode == StatusCodes.Status429TooManyRequests)
            app.Logger.LogWarning("Gateway rate limit exceeded: {Method} {Path} via {Route} -> {StatusCode} in {ElapsedMs} ms from {RemoteIp}", context.Request.Method, context.Request.Path, route, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.Connection.RemoteIpAddress?.ToString());
        else
            app.Logger.LogInformation("Gateway {Method} {Path} via {Route} -> {StatusCode} in {ElapsedMs} ms from {RemoteIp}", context.Request.Method, context.Request.Path, route, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.Connection.RemoteIpAddress?.ToString());
    }
});
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapReverseProxy();
app.MapPlatformHealthChecks();
app.Run();
