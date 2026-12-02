using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Platform.ServiceDefaults.Authorization;
using Xunit;

namespace Ticketing.Tests;

public sealed class PermissionPolicyTests
{
    [Fact]
    public async Task ScopeClaim_GrantsMatchingPermission()
    {
        var user = CreateUser(new Claim("scope", "orders.read products.read"));

        Assert.True(await IsAuthorizedAsync(user, "orders.read"));
    }

    [Fact]
    public async Task JsonPermissionsClaim_GrantsMatchingPermission()
    {
        var user = CreateUser(new Claim("authorization.permissions", "[\"orders.read\",\"products.read\"]"));

        Assert.True(await IsAuthorizedAsync(user, "orders.read"));
    }

    [Fact]
    public async Task NestedJsonPermissionsClaim_GrantsMatchingPermission()
    {
        var user = CreateUser(new Claim(
            "authorization.permissions",
            "{\"orders-api\":{\"scopes\":[\"orders.read\"]}}"));

        Assert.True(await IsAuthorizedAsync(user, "orders.read"));
    }

    [Fact]
    public async Task UnrelatedPermission_DoesNotAuthorizeUser()
    {
        var user = CreateUser(new Claim("scope", "products.read"));

        Assert.False(await IsAuthorizedAsync(user, "orders.read"));
    }

    [Fact]
    public async Task JsonObjectWithFalsePermissionValue_DoesNotAuthorizeUser()
    {
        var user = CreateUser(new Claim(
            "authorization.permissions",
            "{\"payments.refund\":false,\"orders.write\":[]}"));

        Assert.False(await IsAuthorizedAsync(user, "payments.refund"));
        Assert.False(await IsAuthorizedAsync(user, "orders.write"));
    }

    [Fact]
    public async Task JsonObjectWithTruePermissionValue_AuthorizesUser()
    {
        var user = CreateUser(new Claim(
            "authorization.permissions",
            "{\"payments.refund\":true}"));

        Assert.True(await IsAuthorizedAsync(user, "payments.refund"));
    }

    [Fact]
    public async Task AdminRole_AuthorizesAnyPermission()
    {
        var user = CreateUser(new Claim(ClaimTypes.Role, "Admin"));

        Assert.True(await IsAuthorizedAsync(user, "payments.refund"));
    }

    private static ClaimsPrincipal CreateUser(params Claim[] claims)
        => new(new ClaimsIdentity(claims, authenticationType: "test"));

    private static async Task<bool> IsAuthorizedAsync(ClaimsPrincipal user, string permission)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPermissionPolicies(permission);
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(user, resource: null, $"permission:{permission}");
        return result.Succeeded;
    }
}
