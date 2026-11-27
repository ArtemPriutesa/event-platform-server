using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.EntityFrameworkCore;

namespace Platform.IdentityServer;

public static class SeedData
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        // Keep the stores in separate databases so each context can own its schema.
        await using var configCtx = services.GetRequiredService<ConfigurationDbContext>();
        await configCtx.Database.EnsureCreatedAsync();

        await using var grantCtx = services.GetRequiredService<PersistedGrantDbContext>();
        await grantCtx.Database.EnsureCreatedAsync();

        // Seed IdentityResources
        foreach (var resource in Config.IdentityResources)
        {
            if (!await configCtx.IdentityResources.AnyAsync(r => r.Name == resource.Name))
            {
                configCtx.IdentityResources.Add(resource.ToEntity());
                logger.LogInformation("Added IdentityResource: {Name}", resource.Name);
            }
        }

        // Seed ApiScopes
        foreach (var scope in Config.ApiScopes)
        {
            if (!await configCtx.ApiScopes.AnyAsync(s => s.Name == scope.Name))
            {
                configCtx.ApiScopes.Add(scope.ToEntity());
                logger.LogInformation("Added ApiScope: {Name}", scope.Name);
            }
        }

        // Seed ApiResources
        foreach (var apiResource in Config.ApiResources)
        {
            if (!await configCtx.ApiResources.AnyAsync(r => r.Name == apiResource.Name))
            {
                configCtx.ApiResources.Add(apiResource.ToEntity());
                logger.LogInformation("Added ApiResource: {Name}", apiResource.Name);
            }
        }

        // Seed Clients
        foreach (var client in Config.Clients(config))
        {
            if (!await configCtx.Clients.AnyAsync(c => c.ClientId == client.ClientId))
            {
                configCtx.Clients.Add(client.ToEntity());
                logger.LogInformation("Added Client: {ClientId}", client.ClientId);
            }
        }

        await configCtx.SaveChangesAsync();
    }
}
