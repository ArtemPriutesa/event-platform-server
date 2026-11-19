using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Platform.ServiceDefaults.Caching;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Platform.ServiceDefaults;

public static class Extensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();
        builder.Services.AddSingleton(new System.Diagnostics.ActivitySource(builder.Environment.ApplicationName));
        builder.Services.AddServiceDiscovery();
        builder.Services.AddHealthChecks();
        builder.AddRedisDistributedCache("redis");
        builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);
        builder.Services.AddSingleton<CacheTelemetry>();
        builder.Services.AddSingleton<IHybridCache, HybridCache>();
        builder.Services.AddSingleton<GrpcLoggingInterceptor>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<CorrelationIdHandler>();

        // Criterion 1: Standard Resilience Handler for all HTTP clients (no nesting)
        builder.Services.ConfigureHttpClientDefaults(http =>
            http.AddHttpMessageHandler<CorrelationIdHandler>()
                .AddServiceDiscovery()
                .AddStandardResilienceHandler());

        return builder;
    }

    public static WebApplication UsePlatformRequestContext(this WebApplication app)
    {
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.Use(async (context, next) =>
        {
            var source = context.RequestServices.GetRequiredService<System.Diagnostics.ActivitySource>();
            using var activity = source.StartActivity("business.request", System.Diagnostics.ActivityKind.Internal);
            activity?.SetTag("http.request.method", context.Request.Method);
            activity?.SetTag("http.route", context.GetEndpoint()?.DisplayName ?? context.Request.Path.Value);
            try
            {
                await next();
                activity?.SetTag("http.response.status_code", context.Response.StatusCode);
                if (context.Response.StatusCode >= 500) activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
            }
            catch (Exception exception)
            {
                activity?.AddException(exception);
                activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, exception.Message);
                throw;
            }
        });
        return app;
    }

    /// <summary>
    /// Criterion 11: Maps separated liveness and readiness health check endpoints.
    /// /health/live: process only (<100ms), tag "live", no external dependencies.
    /// /health/ready: dependencies, tag "ready", with detailed JSON output for each check.
    /// Available not only in Development.
    /// </summary>
    public static void MapPlatformHealthChecks(this WebApplication app)
    {
        // Liveness: process is alive
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = WriteDetailedJson
        });

        // Readiness: external dependencies ready
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteDetailedJson
        });

        // General /health endpoint (ready checks + all)
        app.MapHealthChecks("/health", new HealthCheckOptions
        {
            Predicate = _ => true,
            ResponseWriter = WriteDetailedJson
        });

        // Compatibility aliases
        app.MapHealthChecks("/alive", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = WriteDetailedJson
        });

        app.MapHealthChecks("/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteDetailedJson
        });
    }

    public static Task WriteDetailedJson(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var result = JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            duration = report.TotalDuration.TotalMilliseconds,
            entries = report.Entries.ToDictionary(
                e => e.Key,
                e => new
                {
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    duration = e.Value.Duration.TotalMilliseconds,
                    tags = e.Value.Tags,
                    exception = e.Value.Exception?.Message
                })
        }, new JsonSerializerOptions { WriteIndented = true });
        return context.Response.WriteAsync(result, Encoding.UTF8);
    }

    public static void AddPlatformSerilog(this ConfigureHostBuilder host, string serviceName)
    {
        host.UseSerilog((context, configuration) => configuration
            .Enrich.FromLogContext()
            .Enrich.WithEnvironmentName()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.WithProperty("ServiceName", serviceName)
            .MinimumLevel.Is(context.HostingEnvironment.IsDevelopment() ? LogEventLevel.Debug : LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .WriteTo.Console(new CompactJsonFormatter())
            .WriteTo.OpenTelemetry(options =>
            {
                var endpoint = context.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
                if (!string.IsNullOrWhiteSpace(endpoint)) options.Endpoint = endpoint;
                options.ResourceAttributes = new Dictionary<string, object> { ["service.name"] = serviceName };
            }));
    }

    private static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(CacheTelemetry.MeterName)
                .AddMeter("Polly")
                .AddMeter("Orders.Api")
                .AddMeter("Catalog.Api")
                .AddMeter("Reviews.Api")
                .AddMeter("EventPlatform.BusinessMetrics"))
            .WithTracing(tracing => tracing
                .AddSource(builder.Environment.ApplicationName)
                .AddAspNetCoreInstrumentation(options => options.RecordException = true)
                .AddHttpClientInstrumentation(options => options.RecordException = true)
                .AddSqlClientInstrumentation(options => options.RecordException = true)
                .AddSource("Npgsql", "MongoDB.Driver.Core.Extensions.DiagnosticSources")
                .AddOtlpExporter());
        return builder;
    }
}
