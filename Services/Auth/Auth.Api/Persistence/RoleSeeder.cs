using Auth.Api.Domain;
using Microsoft.AspNetCore.Identity;

namespace Auth.Api.Persistence;

public static class RoleSeeder
{
    public static readonly string[] DefaultRoles = ["User", "Organizer", "Admin"];

    public static async Task SeedAsync(
        IServiceProvider services,
        IConfiguration configuration,
        bool isDevelopment,
        CancellationToken cancellationToken = default)
    {
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var roleName in DefaultRoles)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new IdentityRole(roleName));
            }
        }

        if (!isDevelopment)
        {
            return;
        }

        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var adminEmail = configuration["SeedAdmin:Email"] ?? "admin@eventplatform.local";
        var adminPassword = configuration["SeedAdmin:Password"] ?? "Admin123!";
        await EnsureUserAsync(userManager, "admin", adminEmail, adminPassword, ["Admin", "User"]);

        var userEmail = configuration["SeedUser:Email"] ?? "user@eventplatform.local";
        var userPassword = configuration["SeedUser:Password"] ?? "User123!";
        await EnsureUserAsync(userManager, "user", userEmail, userPassword, ["User"]);
    }

    private static async Task EnsureUserAsync(
        UserManager<ApplicationUser> userManager,
        string userName,
        string email,
        string password,
        IEnumerable<string> roles)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = userName,
                Email = email,
                EmailConfirmed = true
            };

            var createResult = await userManager.CreateAsync(user, password);
            if (!createResult.Succeeded)
            {
                return;
            }
        }

        foreach (var role in roles)
        {
            if (!await userManager.IsInRoleAsync(user, role))
            {
                await userManager.AddToRoleAsync(user, role);
            }
        }
    }
}
