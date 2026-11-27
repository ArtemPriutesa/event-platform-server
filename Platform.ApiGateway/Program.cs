using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.ServiceDiscovery.Yarp;
using Microsoft.IdentityModel.Tokens;
using Platform.ServiceDefaults;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("api-gateway");

var jwtSection = builder.Configuration.GetSection("JwtSettings");
var issuer = jwtSection["Issuer"] ?? "EventPlatform.Auth";
var audience = jwtSection["Audience"] ?? "EventPlatform.Api";
var secretKey = jwtSection["SecretKey"]
    ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured for ApiGateway.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
            RoleClaimType = ClaimTypes.Role
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Authenticated", policy => policy.RequireAuthenticatedUser());
});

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
            Match = new RouteMatch { Path = "/identity/{**catch-all}" },
            Transforms = [new Dictionary<string, string> { ["PathRemovePrefix"] = "/identity" }]
        },
        new RouteConfig
        {
            RouteId = "auth-public",
            ClusterId = "auth-api",
            Order = -20,
            AuthorizationPolicy = "Anonymous",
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
            RouteId = "orders",
            ClusterId = "orders-api",
            AuthorizationPolicy = "Authenticated",
            Match = new RouteMatch { Path = "/api/orders/{**catch-all}" },
            Transforms =
            [
                new Dictionary<string, string> { ["PathRemovePrefix"] = "/api/orders" },
                new Dictionary<string, string> { ["PathPrefix"] = "/api" }
            ]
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
        new ClusterConfig { ClusterId = "auth-api", Destinations = new Dictionary<string, DestinationConfig> { ["auth"] = new() { Address = "https+http://auth-api" } } },
        new ClusterConfig { ClusterId = "identity-server", Destinations = new Dictionary<string, DestinationConfig> { ["identity"] = new() { Address = "https+http://identity-server" } } },
        new ClusterConfig { ClusterId = "payments-api", Destinations = new Dictionary<string, DestinationConfig> { ["payments"] = new() { Address = "https+http://payments-api" } } },
        new ClusterConfig { ClusterId = "catalog-api", Destinations = new Dictionary<string, DestinationConfig> { ["catalog"] = new() { Address = "https+http://catalog-api" } } },
        new ClusterConfig { ClusterId = "orders-api", Destinations = new Dictionary<string, DestinationConfig> { ["orders"] = new() { Address = "https+http://orders-api" } } },
        new ClusterConfig { ClusterId = "reviews-api", Destinations = new Dictionary<string, DestinationConfig> { ["reviews"] = new() { Address = "https+http://reviews-api" } } },
        new ClusterConfig { ClusterId = "aggregator-api", Destinations = new Dictionary<string, DestinationConfig> { ["aggregator"] = new() { Address = "https+http://aggregator-api" } } }
    ])
    .AddTransforms(builderContext =>
    {
        builderContext.AddRequestTransform(transformContext =>
        {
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
app.UsePlatformRequestContext();
app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    try { await next(); }
    finally
    {
        var route = context.GetEndpoint()?.DisplayName ?? "unmatched";
        if (context.Response.StatusCode is StatusCodes.Status502BadGateway or StatusCodes.Status503ServiceUnavailable)
            app.Logger.LogWarning("Gateway destination unavailable: {Method} {Path} via {Route} -> {StatusCode} in {ElapsedMs} ms from {RemoteIp}", context.Request.Method, context.Request.Path, route, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.Connection.RemoteIpAddress?.ToString());
        else
            app.Logger.LogInformation("Gateway {Method} {Path} via {Route} -> {StatusCode} in {ElapsedMs} ms from {RemoteIp}", context.Request.Method, context.Request.Path, route, context.Response.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.Connection.RemoteIpAddress?.ToString());
    }
});

app.UseAuthentication();
app.UseAuthorization();

app.MapReverseProxy();
app.MapPlatformHealthChecks();
app.Run();
