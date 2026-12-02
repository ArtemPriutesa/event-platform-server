using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.EntityFrameworkCore;

namespace Platform.IdentityServer;

public static class SeedData
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        var configCtx = services.GetRequiredService<ConfigurationDbContext>();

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
            var clientEntity = client.ToEntity();
            var existingClient = await configCtx.Clients
                .Include(c => c.AllowedScopes)
                .SingleOrDefaultAsync(c => c.ClientId == client.ClientId);
            if (existingClient is null)
            {
                configCtx.Clients.Add(clientEntity);
                logger.LogInformation("Added Client: {ClientId}", client.ClientId);
                continue;
            }

            if (client.ClientId == "aggregator_service")
            {
                var existingScopes = existingClient.AllowedScopes
                    .Select(scope => scope.Scope)
                    .ToHashSet(StringComparer.Ordinal);
                var configuredScopes = clientEntity.AllowedScopes
                    .Select(scope => scope.Scope)
                    .ToHashSet(StringComparer.Ordinal);
                if (!existingScopes.SetEquals(configuredScopes))
                {
                    existingClient.AllowedScopes.Clear();
                    foreach (var scope in configuredScopes)
                    {
                        existingClient.AllowedScopes.Add(new Duende.IdentityServer.EntityFramework.Entities.ClientScope
                        {
                            ClientId = existingClient.Id,
                            Scope = scope
                        });
                    }
                    logger.LogInformation("Updated allowed scopes for Client: {ClientId}", client.ClientId);
                }
            }
        }

        await configCtx.SaveChangesAsync();
    }
}
