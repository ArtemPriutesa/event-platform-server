using Microsoft.Extensions.Diagnostics.HealthChecks;
using Platform.ServiceDefaults;
using Platform.ServiceDefaults.Authentication;
using Platform.ServiceDefaults.Authorization;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("payments-api");

builder.Services.AddPlatformAuthentication(builder.Configuration, builder.Environment);

builder.Services.AddPermissionPolicies("payments.read", "payments.process", "payments.refund");
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddProblemDetails();

builder.Services.AddHealthChecks()
    .AddCheck("live", () => HealthCheckResult.Healthy("Payments.Api process is alive"), tags: ["live", "ready"]);

var app = builder.Build();
app.UseExceptionHandler();
app.UsePlatformRequestContext();
app.UseSerilogRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapPlatformHealthChecks();

app.Run();

public partial class Program;
