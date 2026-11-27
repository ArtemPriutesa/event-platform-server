using Auth.Api.Domain;
using Auth.Api.Persistence;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Platform.ServiceDefaults;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var identityConnStr = builder.Configuration.GetConnectionString("IdentityDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityDb");
var configurationStoreConnStr = builder.Configuration.GetConnectionString("IdentityServerConfigurationDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityServerConfigurationDb");
var operationalStoreConnStr = builder.Configuration.GetConnectionString("IdentityServerGrantsDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:IdentityServerGrantsDb");
var jwtSettings = builder.Configuration.GetSection("JwtSettings");
var signingSecret = jwtSettings["SecretKey"]
    ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured for IdentityServer.");
var signingIssuer = jwtSettings["Issuer"] ?? "EventPlatform.Auth";

// ASP.NET Identity — shares ApplicationUser + ApplicationDbContext from Auth.Api
builder.Services.AddDbContext<ApplicationDbContext>(opts =>
    opts.UseSqlServer(identityConnStr));

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(opts =>
{
    opts.SignIn.RequireConfirmedEmail = false; // IdentityServer login does not require confirmed email
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Duende IdentityServer with EF stores
builder.Services.AddIdentityServer(opts =>
{
    opts.Events.RaiseErrorEvents = true;
    opts.Events.RaiseInformationEvents = true;
    opts.Events.RaiseFailureEvents = true;
    opts.Events.RaiseSuccessEvents = true;
    opts.EmitStaticAudienceClaim = true;
    opts.IssuerUri = signingIssuer;
})
.AddSigningCredential(
    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingSecret)),
    SecurityAlgorithms.HmacSha256)
.AddConfigurationStore(opts =>
    opts.ConfigureDbContext = b => b.UseSqlServer(configurationStoreConnStr))
.AddOperationalStore(opts =>
{
    opts.ConfigureDbContext = b => b.UseSqlServer(operationalStoreConnStr);
    opts.EnableTokenCleanup = true;
})
.AddAspNetIdentity<ApplicationUser>();

builder.Services.AddControllersWithViews();
builder.Services.AddRazorPages();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHealthChecks()
    .AddSqlServer(identityConnStr, name: "identity-db")
    .AddSqlServer(configurationStoreConnStr, name: "identityserver-configuration-db")
    .AddSqlServer(operationalStoreConnStr, name: "identityserver-grants-db");

var app = builder.Build();

app.UseStaticFiles();
app.UseRouting();

app.UseIdentityServer();
app.UseAuthorization();

app.MapDefaultControllerRoute();
app.MapRazorPages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    // Create isolated EF store schemas and seed the IdentityServer resources.
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("IdentityServer.Seed");
    await Platform.IdentityServer.SeedData.SeedAsync(scope.ServiceProvider, app.Configuration, logger);
    logger.LogInformation("IdentityServer seed completed");
}

app.MapHealthChecks("/health");

app.Run();

namespace Platform.IdentityServer
{
    public partial class Program { }
}
