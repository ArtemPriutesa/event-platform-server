using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;

namespace Platform.ServiceDefaults.Authorization;

public static class PermissionPolicies
{
    private const string PolicyPrefix = "permission:";

    public static IServiceCollection AddPermissionPolicies(this IServiceCollection services, params string[] permissions)
    {
        services.AddAuthorization(options =>
        {
            foreach (var permission in permissions.Distinct(StringComparer.Ordinal))
            {
                var policy = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement(permission))
                    .Build();
                options.AddPolicy($"{PolicyPrefix}{permission}", policy);
                options.AddPolicy(permission, policy);
            }
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PermissionAuthorizationHandler>());
        return services;
    }

    internal static bool HasPermission(System.Security.Claims.ClaimsPrincipal user, string permission)
    {
        if (user.IsInRole("Admin") || user.IsInRole("admin"))
        {
            return true;
        }

        if (user.FindAll("scope")
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(permission, StringComparer.Ordinal))
        {
            return true;
        }

        return user.FindAll("authorization.permissions")
            .Any(claim => PermissionClaimContains(claim.Value, permission));
    }

    private static bool PermissionClaimContains(string value, string permission)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return ContainsPermission(document.RootElement, permission);
        }
        catch (JsonException)
        {
            return string.Equals(value, permission, StringComparison.Ordinal);
        }
    }

    private static bool ContainsPermission(JsonElement element, string permission)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return string.Equals(element.GetString(), permission, StringComparison.Ordinal);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.EnumerateArray().Any(item => ContainsPermission(item, permission));
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("scopes", out var scopes)
                && scopes.ValueKind == JsonValueKind.Array
                && scopes.EnumerateArray().Any(scope =>
                    scope.ValueKind == JsonValueKind.String
                    && string.Equals(scope.GetString(), permission, StringComparison.Ordinal)))
            {
                return true;
            }

            return element.EnumerateObject().Any(property =>
                (string.Equals(property.Name, permission, StringComparison.Ordinal)
                    && property.Value.ValueKind == JsonValueKind.True)
                || ContainsPermission(property.Value, permission));
        }

        return false;
    }
}

public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (PermissionPolicies.HasPermission(context.User, requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    public RequirePermissionAttribute(string permission)
    {
        Policy = $"permission:{permission}";
    }
}
