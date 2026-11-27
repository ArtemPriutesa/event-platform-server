using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Platform.ServiceDefaults.Authorization;

public static class PermissionPolicies
{
    public static IServiceCollection AddPermissionPolicies(this IServiceCollection services, params string[] permissions)
    {
        services.AddAuthorization(options =>
        {
            foreach (var permission in permissions.Distinct(StringComparer.Ordinal))
            {
                options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser()
                    .RequireAssertion(context => context.User.IsInRole("Admin") || HasPermission(context.User, permission)));
            }
        });
        return services;
    }

    private static bool HasPermission(System.Security.Claims.ClaimsPrincipal user, string permission)
        => user.FindAll("scope")
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(permission, StringComparer.Ordinal);
}
