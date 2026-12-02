using Auth.Api.Domain;
using Auth.Api.Persistence;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.ServiceDefaults;
using System.Security.Cryptography.X509Certificates;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Host.AddPlatformSerilog("identity-server");

var identityConnStr = builder.Configuration.GetConnectionString("IdentityDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityDb");
var configurationStoreConnStr = builder.Configuration.GetConnectionString("IdentityServerConfigurationDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityServerConfigurationDb");
var operationalStoreConnStr = builder.Configuration.GetConnectionString("IdentityServerGrantsDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityServerGrantsDb");
var signingIssuer = builder.Configuration["JwtSettings:Issuer"] ?? "EventPlatform.Auth";

// ASP.NET Identity — shares ApplicationUser + ApplicationDbContext from Auth.Api
builder.Services.AddDbContext<ApplicationDbContext>(opts =>
    opts.UseSqlServer(
        identityConnStr,
        sql => sql.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName)));

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(opts =>
{
    opts.SignIn.RequireConfirmedEmail = true;
    opts.Lockout.MaxFailedAccessAttempts = 5;
    opts.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    opts.Lockout.AllowedForNewUsers = true;
    opts.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Duende IdentityServer requires asymmetric signing credentials.
var identityServerBuilder = builder.Services.AddIdentityServer(opts =>
{
    opts.Events.RaiseErrorEvents = true;
    opts.Events.RaiseInformationEvents = true;
    opts.Events.RaiseFailureEvents = true;
    opts.Events.RaiseSuccessEvents = true;
    opts.EmitStaticAudienceClaim = true;
    opts.IssuerUri = signingIssuer;
});

if (builder.Environment.IsDevelopment())
{
    identityServerBuilder.AddDeveloperSigningCredential();
}
else
{
    var certificatePath = builder.Configuration["IdentityServer:SigningCertificate:Path"]
        ?? throw new InvalidOperationException("IdentityServer:SigningCertificate:Path must be configured outside Development.");
    var certificatePassword = builder.Configuration["IdentityServer:SigningCertificate:Password"];
    var signingCertificate = X509CertificateLoader.LoadPkcs12FromFile(
        certificatePath,
        certificatePassword,
        X509KeyStorageFlags.EphemeralKeySet);
    identityServerBuilder.AddSigningCredential(signingCertificate);
}

identityServerBuilder.AddConfigurationStore(opts =>
    opts.ConfigureDbContext = b => b.UseSqlServer(
        configurationStoreConnStr,
        sql => sql.MigrationsAssembly(typeof(Platform.IdentityServer.Program).Assembly.FullName)))
.AddOperationalStore(opts =>
{
    opts.ConfigureDbContext = b => b.UseSqlServer(
        operationalStoreConnStr,
        sql => sql.MigrationsAssembly(typeof(Platform.IdentityServer.Program).Assembly.FullName));
    opts.EnableTokenCleanup = true;
})
.AddAspNetIdentity<ApplicationUser>()
.AddCustomAuthorizeRequestValidator<Platform.IdentityServer.Security.RoleBasedScopeAuthorizeRequestValidator>();

builder.Services.AddProblemDetails();

builder.Services.AddControllersWithViews();
builder.Services.AddRazorPages();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHealthChecks()
    .AddSqlServer(identityConnStr, name: "identity-db", tags: ["database", "ready"], timeout: TimeSpan.FromSeconds(5))
    .AddSqlServer(configurationStoreConnStr, name: "identityserver-configuration-db", tags: ["database", "ready"], timeout: TimeSpan.FromSeconds(5))
    .AddSqlServer(operationalStoreConnStr, name: "identityserver-grants-db", tags: ["database", "ready"], timeout: TimeSpan.FromSeconds(5))
    .AddCheck("live", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy("IdentityServer process is alive"), tags: ["live"]);

var app = builder.Build();

app.UseExceptionHandler();
app.UsePlatformRequestContext();
app.UseStaticFiles();
app.UseRouting();

app.UseIdentityServer();
app.UseAuthorization();

app.MapDefaultControllerRoute();
app.MapRazorPages();
app.MapPlatformHealthChecks();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

var runMigrations = app.Configuration.GetValue(
    "IdentityServer:RunMigrationsOnStartup",
    true);
if (runMigrations)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>().Database.MigrateAsync();
}

var seedConfiguration = app.Configuration.GetValue(
    "IdentityServer:SeedConfigurationOnStartup",
    true);
if (seedConfiguration)
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("IdentityServer.Seed");
    await Platform.IdentityServer.SeedData.SeedAsync(scope.ServiceProvider, app.Configuration, logger);
    logger.LogInformation("IdentityServer seed completed");
}

app.Run();

namespace Platform.IdentityServer
{
    public partial class Program { }
}
