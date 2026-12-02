using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Platform.ServiceDefaults.Caching;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Platform.ServiceDefaults;

public static class Extensions
{
    private static readonly JsonSerializerOptions HealthJsonOptions = new() { WriteIndented = true };

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();
        builder.Services.AddSingleton(_ => new System.Diagnostics.ActivitySource(builder.Environment.ApplicationName));
        builder.Services.AddServiceDiscovery();
        builder.Services.AddHealthChecks();
        builder.AddRedisDistributedCache("redis", settings => settings.DisableHealthChecks = true);
        builder.Services.AddMemoryCache(options => options.SizeLimit = 10_000);
        builder.Services.AddSingleton<CacheTelemetry>();
        builder.Services.AddSingleton<IHybridCache, HybridCache>();
        builder.Services.AddSingleton<GrpcLoggingInterceptor>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<ICorrelationContext, CorrelationContext>();
        builder.Services.AddTransient<CorrelationIdHandler>();

        // Criterion 1: Standard Resilience Handler for all HTTP clients (no nesting)
        builder.Services.ConfigureHttpClientDefaults(http =>
            http.AddHttpMessageHandler<CorrelationIdHandler>()
                .AddServiceDiscovery()
                .AddStandardResilienceHandler());

        builder.Services.Configure<ExceptionHandlerOptions>(options =>
        {
            options.SuppressDiagnosticsCallback = context =>
                context.Exception is OperationCanceledException
                && context.HttpContext.RequestAborted.IsCancellationRequested;
        });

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
            try
            {
                await next();
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                    ?? context.GetEndpoint()?.DisplayName
                    ?? context.Request.Path.Value;
                activity?.SetTag("http.route", route);
                activity?.SetTag("http.response.status_code", context.Response.StatusCode);
                if (context.Response.StatusCode >= 500) activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
                }
                activity?.SetTag("http.response.status_code", context.Response.StatusCode);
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

    public static void MapPlatformHealthChecks(this WebApplication app)
    {
        // Liveness: process is alive
        app.MapPlatformHealthCheck("/health/live", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = WriteDetailedJson
        });

        // Readiness: external dependencies ready
        app.MapPlatformHealthCheck("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteDetailedJson
        });

        // General /health endpoint (ready checks + all)
        app.MapPlatformHealthCheck("/health", new HealthCheckOptions
        {
            Predicate = _ => true,
            ResponseWriter = WriteDetailedJson
        });

        // Compatibility aliases
        app.MapPlatformHealthCheck("/alive", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("live"),
            ResponseWriter = WriteDetailedJson
        });

        app.MapPlatformHealthCheck("/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = WriteDetailedJson
        });
    }

    private static IEndpointConventionBuilder MapPlatformHealthCheck(
        this WebApplication app,
        string pattern,
        HealthCheckOptions options)
    {
        var pipeline = ((IEndpointRouteBuilder)app).CreateApplicationBuilder()
            .Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    if (!context.Response.HasStarted)
                    {
                        context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
                    }
                }
            })
            .UseMiddleware<HealthCheckMiddleware>(Options.Create(options))
            .Build();

        return app.Map(pattern, pipeline)
            .WithDisplayName("Health checks")
            .AllowAnonymous();
    }

    public static Task WriteDetailedJson(HttpContext context, HealthReport report)
    {
        var isDevelopment = context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true;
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
                    exception = isDevelopment ? e.Value.Exception?.Message : null
                })
        }, HealthJsonOptions);
        return context.Response.WriteAsync(result, Encoding.UTF8, context.RequestAborted);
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
                .AddSource("Platform.Messaging")
                .AddAspNetCoreInstrumentation(options => options.RecordException = true)
                .AddHttpClientInstrumentation(options => options.RecordException = true)
                .AddSqlClientInstrumentation(options => options.RecordException = true)
                .AddSource("Npgsql", "MongoDB.Driver.Core.Extensions.DiagnosticSources")
                .AddOtlpExporter());
        return builder;
    }
}
