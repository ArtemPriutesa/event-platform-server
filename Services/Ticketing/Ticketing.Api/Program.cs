using AutoMapper;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Serilog.Context;
using Serilog.Events;
using Ticketing.Api.Extensions;
using Ticketing.Api.Persistence;
using Ticketing.Bll.Mapping;
using Ticketing.Bll.Services;
using Ticketing.Dal.Persistence;
using Ticketing.Dal.Repositories;
using Ticketing.Dal.UnitOfWork;
using Ticketing.Domain.Entities;
using Ticketing.Domain.Exceptions;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authorization;
using Platform.EventBus;
using Ticketing.Api.Grpc;
using Ticketing.Api.HealthChecks;
using Ticketing.Api.Metrics;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("orders-api");
var connectionString = builder.Configuration.GetConnectionString("Ticketing");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Aspire did not provide the 'Ticketing' connection string. Start the service through Platform.AppHost.");
}

builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcLoggingInterceptor>());
builder.Services.AddGrpcHealthChecks();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<TicketingExceptionHandler>();

var jwtSection = builder.Configuration.GetSection("JwtSettings");
var jwtIssuer = jwtSection["Issuer"] ?? "EventPlatform.Auth";
var jwtAudience = jwtSection["Audience"] ?? "EventPlatform.Api";
var jwtSecretKey = jwtSection["SecretKey"]
    ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured for Ticketing.Api.");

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
builder.Services.AddPermissionPolicies("orders.read", "orders.write");

// Criterion 6 & 7: Register OrdersMetrics as Singleton
builder.Services.AddSingleton<OrdersMetrics>();

// Частина 1.2 — Підключення через Aspire.RabbitMQ.Client
builder.AddRabbitMQClient("messaging");

// Частина 2.2 — Реєстрація IEventPublisher
builder.Services.AddEventPublisher();

builder.Services.AddDbContext<TicketingDbContext>(options => options
    .UseNpgsql(connectionString)
    .EnableDetailedErrors(builder.Environment.IsDevelopment()));
builder.Services.AddScoped<ITicketTypeRepository, TicketTypeRepository>();
builder.Services.AddScoped<IReservationRepository, ReservationRepository>();
builder.Services.AddScoped<IEagerReservationRepository, EagerReservationRepository>();
builder.Services.AddScoped<IExplicitReservationRepository, ExplicitReservationRepository>();
builder.Services.AddScoped<IReservationTicketTypeRepository, ReservationTicketTypeRepository>();
builder.Services.AddScoped<ITicketRepository, TicketRepository>();
builder.Services.AddScoped<IProcessedEventsRepository, ProcessedEventsRepository>();
builder.Services.AddScoped<IEventCopyRepository, EventCopyRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<ITicketingService, TicketingService>();
builder.Services.AddScoped<Ticketing.Bll.Caching.ITicketingCacheService, Ticketing.Bll.Caching.TicketingCacheService>();

// Частина 3.2 — Реєстрація обробників інтеграційних подій (Scoped)
builder.Services.AddScoped<Ticketing.Api.IntegrationEvents.Handlers.IIntegrationEventHandler<Platform.EventBus.Events.EventTitleChangedEvent>, Ticketing.Api.IntegrationEvents.Handlers.EventTitleChangedEventHandler>();
builder.Services.AddScoped<Ticketing.Api.IntegrationEvents.Handlers.IIntegrationEventHandler<Platform.EventBus.Events.EventRenamedEvent>, Ticketing.Api.IntegrationEvents.Handlers.EventRenamedEventHandler>();
builder.Services.AddScoped<Ticketing.Api.IntegrationEvents.Handlers.IIntegrationEventHandler<Platform.EventBus.Events.ProductPriceChangedEvent>, Ticketing.Api.IntegrationEvents.Handlers.ProductPriceChangedEventHandler>();
builder.Services.AddScoped<Ticketing.Api.IntegrationEvents.Handlers.IIntegrationEventHandler<Platform.EventBus.Events.ProductRenamedEvent>, Ticketing.Api.IntegrationEvents.Handlers.ProductRenamedEventHandler>();

// Частина 3.1 — Реєстрація фонового споживача черги RabbitMQ
builder.Services.AddHostedService<Ticketing.Api.IntegrationEvents.EventCatalogEventsConsumer>();
builder.Services.AddValidatorsFromAssemblyContaining<Ticketing.Bll.Validation.TicketTypeQueryValidator>();
builder.Services.AddAutoMapper(configuration =>
{
    configuration.LicenseKey = builder.Configuration["AutoMapper:LicenseKey"];
    configuration.AddProfile<TicketingMappingProfile>();
});

// Criterion 8, 9, 11: Register database & redis health checks with timeout 5s, tags "database", "ready", "cache", "live"
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("ticketing_database", HealthStatus.Unhealthy, tags: new[] { "database", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, tags: new[] { "cache", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck("live", () => HealthCheckResult.Healthy("Ticketing process is alive"), tags: new[] { "live" });

var app = builder.Build();
app.Services.GetRequiredService<AutoMapper.IConfigurationProvider>().AssertConfigurationIsValid();
app.UsePlatformRequestContext();
app.UseExceptionHandler();
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

using (var scope = app.Services.CreateScope())
{
    var context = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
    await context.Database.MigrateAsync();
    if (app.Environment.IsDevelopment())
    {
        await TicketingDbInitializer.SeedAsync(context);
    }
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGrpcService<TicketingGrpcService>();

// Criterion 10: Map gRPC health checks protocol service
app.MapGrpcHealthChecksService();

// Criterion 11: Map separated /health/live and /health/ready endpoints
app.MapPlatformHealthChecks();

app.Run();

public partial class Program;
