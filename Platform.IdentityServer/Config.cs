using Duende.IdentityServer.Models;

namespace Platform.IdentityServer;

public static class Config
{
    public static IEnumerable<IdentityResource> IdentityResources =>
    [
        new IdentityResources.OpenId(),
        new IdentityResources.Profile(),
        new IdentityResources.Email(),
    ];

    public static IEnumerable<ApiScope> ApiScopes =>
    [
        new ApiScope("orders.read",   "Read orders"),
        new ApiScope("orders.write",  "Write orders"),
        new ApiScope("products.read",  "Read products"),
        new ApiScope("products.write", "Write products"),
        new ApiScope("reviews.read", "Read reviews"),
        new ApiScope("reviews.write", "Write reviews"),
        new ApiScope("payments.read",    "Read payments"),
        new ApiScope("payments.process", "Process payments"),
        new ApiScope("payments.refund",  "Refund payments"),
    ];

    public static IEnumerable<ApiResource> ApiResources =>
    [
        new ApiResource("EventPlatform.Api", "Event Platform APIs")
        {
            Scopes =
            {
                "orders.read", "orders.write",
                "products.read", "products.write",
                "reviews.read", "reviews.write",
                "payments.read", "payments.process", "payments.refund"
            }
        },
    ];

    public static IEnumerable<Client> Clients(IConfiguration config) =>
    [
        // Postman client — AuthorizationCode
        new Client
        {
            ClientId = "postman",
            ClientName = "Postman",
            AllowedGrantTypes = GrantTypes.Code,
            ClientSecrets = { new Secret(config["IdentityServer:PostmanClientSecret"]!.Sha256()) },
            RedirectUris = { "https://oauth.pstmn.io/v1/callback" },
            AllowOfflineAccess = true,
            AllowedScopes = { "openid", "profile", "email", "orders.read", "orders.write",
                              "products.read", "products.write", "reviews.read", "reviews.write", "payments.read", "payments.process", "payments.refund" },
        },
        // Aggregator service — Client Credentials
        new Client
        {
            ClientId = "aggregator_service",
            ClientName = "Aggregator Service",
            AllowedGrantTypes = GrantTypes.ClientCredentials,
            ClientSecrets = { new Secret(config["IdentityServer:AggregatorClientSecret"]!.Sha256()) },
            AllowedScopes = { "orders.read", "orders.write", "products.read", "products.write", "reviews.read", "reviews.write", "payments.read", "payments.process", "payments.refund" },
        },
        // Swagger UI — AuthorizationCode + PKCE
        new Client
        {
            ClientId = "swagger",
            ClientName = "Swagger UI",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = true,
            RequireClientSecret = false,
            RedirectUris = { "https://localhost:5001/swagger/oauth2-redirect.html" },
            AllowedCorsOrigins = { "https://localhost:5001" },
            AllowedScopes = { "openid", "profile", "email", "orders.read", "orders.write",
                              "products.read", "products.write", "reviews.read", "reviews.write", "payments.read", "payments.process", "payments.refund" },
        },
    ];
}
