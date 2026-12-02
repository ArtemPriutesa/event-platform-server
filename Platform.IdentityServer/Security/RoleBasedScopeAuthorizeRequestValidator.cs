using Auth.Api.Domain;
using Duende.IdentityServer.Validation;
using Microsoft.AspNetCore.Identity;

namespace Platform.IdentityServer.Security;

public sealed class RoleBasedScopeAuthorizeRequestValidator(
    UserManager<ApplicationUser> userManager) : ICustomAuthorizeRequestValidator
{
    private static readonly HashSet<string> AdminOnlyScopes = new(StringComparer.Ordinal)
    {
        "payments.process",
        "payments.refund"
    };

    private static readonly HashSet<string> ElevatedWriteScopes = new(StringComparer.Ordinal)
    {
        "orders.write",
        "products.write",
        "reviews.write"
    };

    public async Task ValidateAsync(CustomAuthorizeRequestValidationContext context)
    {
        var result = context.Result;
        if (result is null || result.IsError)
        {
            return;
        }

        var validated = result.ValidatedRequest;
        var subject = validated.Subject;
        if (subject is null || subject.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var requestedScopes = validated.ValidatedResources?.RawScopeValues;
        if (requestedScopes is null || !requestedScopes.Any())
        {
            return;
        }

        var requiresAdmin = requestedScopes.Any(AdminOnlyScopes.Contains);
        var requiresElevated = requestedScopes.Any(ElevatedWriteScopes.Contains);
        if (!requiresAdmin && !requiresElevated)
        {
            return;
        }

        var user = await userManager.GetUserAsync(subject);
        if (user is null)
        {
            result.IsError = true;
            result.Error = "access_denied";
            result.ErrorDescription = "User account was not found.";
            return;
        }

        var roles = (await userManager.GetRolesAsync(user))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (requiresAdmin && !roles.Contains("Admin"))
        {
            result.IsError = true;
            result.Error = "invalid_scope";
            result.ErrorDescription = "Requested payment administration scopes require the Admin role.";
            return;
        }

        if (requiresElevated && !roles.Contains("Admin") && !roles.Contains("Manager"))
        {
            result.IsError = true;
            result.Error = "invalid_scope";
            result.ErrorDescription = "Requested write scopes require the Admin or Manager role.";
        }
    }
}
