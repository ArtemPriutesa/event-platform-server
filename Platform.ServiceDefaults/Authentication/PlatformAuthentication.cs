using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Platform.ServiceDefaults.Authentication;

public static class PlatformAuthentication
{
    private const string SelectorScheme = "platform-token";
    private const string AuthApiScheme = "auth-api";
    private const string IdentityServerScheme = "identity-server";
    private const string KeycloakScheme = "keycloak";

    public static IServiceCollection AddPlatformAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var jwtSettings = configuration.GetSection("JwtSettings");
        var issuer = jwtSettings["Issuer"] ?? "EventPlatform.Auth";
        var audience = jwtSettings["Audience"] ?? "EventPlatform.Api";
        var secret = jwtSettings["SecretKey"]
            ?? throw new InvalidOperationException("JwtSettings:SecretKey is not configured.");
        if (Encoding.UTF8.GetByteCount(secret) < 32)
        {
            throw new InvalidOperationException("JwtSettings:SecretKey must be at least 32 bytes long.");
        }

        var identityServer = configuration.GetSection("Authentication:IdentityServer");
        var identityServerAuthority = identityServer["Authority"];
        var identityServerIssuer = identityServer["Issuer"] ?? issuer;
        var identityServerAudience = identityServer["Audience"] ?? audience;
        var keycloak = configuration.GetSection("Authentication:Keycloak");
        var keycloakAuthority = keycloak["Authority"];
        var keycloakAudience = keycloak["Audience"] ?? audience;

        var hasIdentityServer = !string.IsNullOrWhiteSpace(identityServerAuthority);
        var hasKeycloak = !string.IsNullOrWhiteSpace(keycloakAuthority);

        var authentication = services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = SelectorScheme;
            options.DefaultChallengeScheme = SelectorScheme;
            options.DefaultScheme = SelectorScheme;
        });

        authentication
            .AddPolicyScheme(SelectorScheme, null, options =>
            {
                options.ForwardDefaultSelector = context =>
                    SelectScheme(
                        context.Request.Headers.Authorization.ToString(),
                        hasIdentityServer,
                        keycloakAuthority);
            })
            .AddJwtBearer(AuthApiScheme, options =>
            {
                ConfigureJwtBearer(options);
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = JwtRegisteredClaimNames.UniqueName,
                    RoleClaimType = ClaimTypes.Role
                };
            });

        if (hasIdentityServer)
        {
            authentication.AddJwtBearer(IdentityServerScheme, options =>
            {
                ConfigureJwtBearer(options);
                options.Authority = identityServerAuthority;
                options.Audience = identityServerAudience;
                options.RequireHttpsMetadata = identityServer.GetValue(
                    "RequireHttpsMetadata",
                    !environment.IsDevelopment());
                options.TokenValidationParameters.ValidIssuer = identityServerIssuer;
                options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
                options.TokenValidationParameters.NameClaimType = JwtRegisteredClaimNames.UniqueName;
                options.TokenValidationParameters.RoleClaimType = "role";
            });
        }

        if (hasKeycloak)
        {
            authentication.AddJwtBearer(KeycloakScheme, options =>
            {
                ConfigureJwtBearer(options);
                options.Authority = keycloakAuthority;
                options.Audience = keycloakAudience;
                options.RequireHttpsMetadata = keycloak.GetValue(
                    "RequireHttpsMetadata",
                    !environment.IsDevelopment());
                options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
                options.TokenValidationParameters.NameClaimType = JwtRegisteredClaimNames.PreferredUsername;
                options.TokenValidationParameters.RoleClaimType = "role";
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        ProjectKeycloakRealmRoles(context.Principal);
                        return Task.CompletedTask;
                    }
                };
            });
        }

        return services;
    }

    internal static string SelectScheme(
        string? authorization,
        bool hasIdentityServer,
        string? keycloakAuthority)
    {
        if (string.IsNullOrWhiteSpace(authorization)
            || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthApiScheme;
        }

        var token = authorization["Bearer ".Length..].Trim();
        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(token))
        {
            return AuthApiScheme;
        }

        JwtSecurityToken jwt;
        try
        {
            jwt = handler.ReadJwtToken(token);
        }
        catch (Exception)
        {
            return AuthApiScheme;
        }

        if (string.Equals(jwt.Header.Alg, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal))
        {
            return AuthApiScheme;
        }

        var tokenIssuer = jwt.Issuer?.TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(keycloakAuthority)
            && !string.IsNullOrWhiteSpace(tokenIssuer)
            && string.Equals(
                tokenIssuer,
                keycloakAuthority.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase))
        {
            return KeycloakScheme;
        }

        return hasIdentityServer ? IdentityServerScheme : AuthApiScheme;
    }

    private static void ProjectKeycloakRealmRoles(ClaimsPrincipal? principal)
    {
        if (principal?.Identity is not ClaimsIdentity identity)
        {
            return;
        }

        var realmAccess = identity.FindFirst("realm_access")?.Value;
        if (string.IsNullOrWhiteSpace(realmAccess))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(realmAccess);
            if (!document.RootElement.TryGetProperty("roles", out var roles)
                || roles.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var roleElement in roles.EnumerateArray())
            {
                if (roleElement.ValueKind == JsonValueKind.String)
                {
                    var role = roleElement.GetString();
                    if (!string.IsNullOrWhiteSpace(role) && !identity.HasClaim("role", role))
                    {
                        identity.AddClaim(new Claim("role", role));
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed realm_access claim.
        }
    }

    private static void ConfigureJwtBearer(JwtBearerOptions options)
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
    }
}
