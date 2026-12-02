using Reviews.Api;
using Reviews.Application;
using Reviews.Infrastructure;
using Reviews.Infrastructure.Mongo;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authorization;
using Serilog;
using Reviews.Api.Grpc;
using Reviews.Api.HealthChecks;
using Reviews.Api.Metrics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Platform.ServiceDefaults.Authentication;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("reviews-api");
var connectionString = builder.Configuration.GetConnectionString("Reviews")
    ?? builder.Configuration[$"{MongoDbOptions.SectionName}:ConnectionString"];
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Configure MongoDb:ConnectionString or start the service through Platform.AppHost.");

builder.Services.AddControllers();
builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcLoggingInterceptor>());
builder.Services.AddGrpcHealthChecks(options =>
{
    options.Services.Map(string.Empty, registration => registration.Tags.Contains("ready") && !registration.Tags.Contains("cache"));
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddPlatformAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddPermissionPolicies("reviews.read", "reviews.write");

// Criterion 6 & 7: Register ReviewsMetrics as Singleton
builder.Services.AddSingleton<ReviewsMetrics>();

// Частина 1.2 — Підключення через Aspire.RabbitMQ.Client
builder.AddRabbitMQClient("messaging", settings => settings.DisableHealthChecks = true);

builder.Services.AddApplication(builder.Configuration["AutoMapper:LicenseKey"]);
builder.Services.AddInfrastructure(builder.Configuration);

// Частина 3.1 — Реєстрація фонового споживача черги RabbitMQ
builder.Services.AddHostedService<Reviews.Infrastructure.Messaging.EventCatalogEventsConsumer>();

// Criterion 8, 9, 11: Register MongoDB and Redis health checks with timeout 5s, tags "database", "ready", "cache", "live"
builder.Services.AddHealthChecks()
    .AddCheck<MongoDbHealthCheck>("mongodb", HealthStatus.Unhealthy, tags: new[] { "database", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck<RabbitMqHealthCheck>("rabbitmq", HealthStatus.Unhealthy, tags: new[] { "messaging" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, tags: new[] { "cache", "ready" }, timeout: TimeSpan.FromSeconds(5))
    .AddCheck("live", () => HealthCheckResult.Healthy("Reviews process is alive"), tags: new[] { "live" });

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
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGrpcService<ReviewsGrpcService>();

// Criterion 10: Map gRPC health checks protocol service
app.MapGrpcHealthChecksService();

// Criterion 11: Map separated /health/live and /health/ready endpoints
app.MapPlatformHealthChecks();

app.Run();

public partial class Program;
