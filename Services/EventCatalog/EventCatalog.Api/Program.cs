using EventCatalog.Bll.Events;
using EventCatalog.Dal.Events;
using EventCatalog.Dal.Connection;
using EventCatalog.Dal.Repositories;
using EventCatalog.Dal.UnitOfWork;
using EventCatalog.Api.Extensions;
using EventCatalog.Domain.Catalog;
using Npgsql;
using Dapper;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authorization;
using Platform.EventBus;
using Serilog;
using EventCatalog.Api.Grpc;
using EventCatalog.Api.HealthChecks;
using EventCatalog.Api.Metrics;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("catalog-api");

builder.Services.AddControllers();
builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcLoggingInterceptor>());
builder.Services.AddGrpcHealthChecks();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var jwtSection = builder.Configuration.GetSection("JwtSettings");
var jwtIssuer = jwtSection["Issuer"] ?? "EventPlatform.Auth";
var jwtAudience = jwtSection["Audience"] ?? "EventPlatform.Api";
var jwtSecretKey = jwtSection["SecretKey"]
    ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured for EventCatalog.Api.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecretKey)),
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
            RoleClaimType = ClaimTypes.Role
        };
    });
builder.Services.AddPermissionPolicies("products.read", "products.write");

// Criterion 6 & 7: Register CatalogMetrics as Singleton
builder.Services.AddSingleton<CatalogMetrics>();

// Частина 1.2 — Підключення через Aspire.RabbitMQ.Client
builder.AddRabbitMQClient("messaging");

// Частина 2.2 — Реєстрація IEventPublisher
builder.Services.AddEventPublisher();

var connectionString = builder.Configuration.GetConnectionString("EventCatalog");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Aspire did not provide the 'EventCatalog' connection string. Start the service through Platform.AppHost.");
}

DefaultTypeMap.MatchNamesWithUnderscores = true;
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddScoped<IDbSession, DbSession>();
builder.Services.AddScoped<IEventRepository, EventRepository>();
builder.Services.AddScoped<ICategoryRepository, AdoNetCategoryRepository>();
builder.Services.AddScoped<IOrganizerRepository, AdoNetOrganizerRepository>();
builder.Services.AddScoped<ITagRepository, AdoNetTagRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IEventService, EventService>();
builder.Services.AddAutoMapper(configuration =>
    configuration.AddMaps(typeof(EventCatalogMappingProfile).Assembly));

// Criterion 8, 9, 11: Register database & redis health checks with timeout 5s, tags "database", "ready", "cache", "live"
builder.Services.AddHealthChecks()
    .AddCheck<PostgreSqlHealthCheck>("event_catalog_database", HealthStatus.Unhealthy, tags: new[] { "database", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, tags: new[] { "cache", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck("live", () => HealthCheckResult.Healthy("EventCatalog process is alive"), tags: new[] { "live" });

var app = builder.Build();

// Частина 1.3 — Оголошення топології на старті
try
{
    var connection = app.Services.GetRequiredService<RabbitMQ.Client.IConnection>();
    await using var channel = await connection.CreateChannelAsync();
    await Platform.EventBus.Topology.Topology.DeclareTopologyAsync(channel);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Failed to declare RabbitMQ topology at startup; will be declared by consumers");
}
app.UsePlatformRequestContext();
app.UseSerilogRequestLogging();

app.Services.GetRequiredService<AutoMapper.IConfigurationProvider>().AssertConfigurationIsValid();
app.UseMiddleware<EventCatalogExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGrpcService<CatalogGrpcService>();

// Criterion 10: Map gRPC health checks protocol service
app.MapGrpcHealthChecksService();

// Criterion 11: Map separated /health/live and /health/ready endpoints
app.MapPlatformHealthChecks();

app.Run();
