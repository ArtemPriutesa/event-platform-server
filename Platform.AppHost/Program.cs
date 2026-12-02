using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Aspire.Hosting.ApplicationModel;

var builder = DistributedApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

const string postgresPasswordName = "postgres-password";
var postgresPasswordValue = builder.Configuration[$"Parameters:{postgresPasswordName}"];
if (string.IsNullOrWhiteSpace(postgresPasswordValue))
    throw new InvalidOperationException("Set the Parameters:postgres-password user secret before starting AppHost.");
var postgresPassword = builder.AddParameter(postgresPasswordName, postgresPasswordValue, secret: true);
var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithDataVolume("event-platform-laba7-postgres-data")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-postgres");
var eventCatalogDatabase = postgres.AddDatabase("EventCatalog", "event_catalog");
var ticketingDatabase = postgres.AddDatabase("Ticketing", "ticketing");
var keycloakDatabase = postgres.AddDatabase("KeycloakDb", "keycloak");

const string mongoPasswordName = "mongo-password";
var mongoPasswordValue = builder.Configuration[$"Parameters:{mongoPasswordName}"];
if (string.IsNullOrWhiteSpace(mongoPasswordValue))
    throw new InvalidOperationException("Set the Parameters:mongo-password user secret before starting AppHost.");
var mongoPassword = builder.AddParameter(mongoPasswordName, mongoPasswordValue, secret: true);
var mongoUsername = builder.AddParameter("mongo-username", "admin");
// Use a persistent generic container so MongoDB is reused across AppHost runs.
// The MongoDB hosting integration's health check currently cannot resolve its
// connection string after it reuses a persistent container.
var mongo = builder.AddContainer("mongo", "mongo", "8.0")
    .WithArgs("--auth", "--bind_ip_all")
    .WithEndpoint(targetPort: 27017, name: "mongodb")
    .WithEnvironment("MONGO_INITDB_ROOT_USERNAME", mongoUsername)
    .WithEnvironment("MONGO_INITDB_ROOT_PASSWORD", mongoPassword)
    .WithVolume("event-platform-laba7-mongo-data", "/data/db")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-mongo");
var mongoEndpoint = mongo.GetEndpoint("mongodb");
var escapedMongoUsername = Uri.EscapeDataString("admin");
var escapedMongoPassword = builder.AddParameter("mongo-password-uri", Uri.EscapeDataString(mongoPasswordValue), secret: true);
var reviewsDatabase = builder.AddConnectionString(
    "Reviews",
    ReferenceExpression.Create(
        $"mongodb://{escapedMongoUsername}:{escapedMongoPassword}@{mongoEndpoint.Property(EndpointProperty.HostAndPort)}/event_platform_payments?authSource=admin"));
var redis = builder.AddRedis("redis")
    .WithDataVolume("event-platform-laba7-redis-data")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-redis");

// SQL Server for Auth.Api (IdentityDb)
var sqlPassword = builder.AddParameter("sql-password", secret: true);
var sqlServer = builder.AddSqlServer("sqlserver", password: sqlPassword)
    .WithDataVolume("event-platform-identity-sql-data")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-sqlserver");
var identityDatabase = sqlServer.AddDatabase("IdentityDb");
var identityServerConfigurationDatabase = sqlServer.AddDatabase("IdentityServerConfigurationDb");
var identityServerGrantsDatabase = sqlServer.AddDatabase("IdentityServerGrantsDb");

var jwtSecret = builder.AddParameter("jwt-secret", secret: true);
var keycloakAdminPassword = builder.AddParameter("keycloak-admin-password", secret: true);
var postmanClientSecretValue = builder.Configuration["Parameters:identityserver-postman-client-secret"]
    ?? (builder.Environment.IsDevelopment() ? "postman-secret-change-in-prod" : null)
    ?? throw new InvalidOperationException("Set Parameters:identityserver-postman-client-secret before starting AppHost outside Development.");
var postmanClientSecret = builder.AddParameter(
    "identityserver-postman-client-secret",
    postmanClientSecretValue,
    secret: true);
var aggregatorClientSecretValue = builder.Configuration["Parameters:identityserver-aggregator-client-secret"]
    ?? (builder.Environment.IsDevelopment() ? "aggregator-secret-change-in-prod" : null)
    ?? throw new InvalidOperationException("Set Parameters:identityserver-aggregator-client-secret before starting AppHost outside Development.");
var aggregatorClientSecret = builder.AddParameter(
    "identityserver-aggregator-client-secret",
    aggregatorClientSecretValue,
    secret: true);

var keycloak = builder.AddContainer("keycloak", "quay.io/keycloak/keycloak", "26.2")
    .WithArgs("start-dev")
    .WithHttpEndpoint(port: 8080, targetPort: 8080, name: "http")
    .WithHttpHealthCheck("/realms/master", endpointName: "http")
    .WithEnvironment("KC_DB", "postgres")
    .WithEnvironment("KC_DB_URL", "jdbc:postgresql://postgres:5432/keycloak")
    .WithEnvironment("KC_DB_USERNAME", "postgres")
    .WithEnvironment("KC_DB_PASSWORD", postgresPassword)
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", keycloakAdminPassword)
    .WithReference(keycloakDatabase)
    .WaitFor(keycloakDatabase)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-keycloak");

// Частина 1.1 — RabbitMQ брокер із volume та Management Plugin (порт 15672)
var rabbit = builder.AddRabbitMQ("messaging")
    .WithDataVolume("event-platform-rabbitmq-data")
    .WithManagementPlugin()
    .WithLifetime(ContainerLifetime.Persistent)
    .WithContainerName("event-platform-rabbitmq");

var auth = builder.AddProject<Projects.Auth_Api>("auth-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(identityDatabase)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(identityDatabase);

var identityServer = builder.AddProject<Projects.IdentityServer>("identity-server")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("IdentityServer__PostmanClientSecret", postmanClientSecret)
    .WithEnvironment("IdentityServer__AggregatorClientSecret", aggregatorClientSecret)
    .WithEnvironment("JwtSettings__Issuer", "EventPlatform.Auth")
    .WithEnvironment("JwtSettings__Audience", "EventPlatform.Api")
    .WithReference(identityDatabase)
    .WithReference(identityServerConfigurationDatabase)
    .WithReference(identityServerGrantsDatabase)
    .WithReference(redis)
    .WaitFor(identityDatabase)
    .WaitFor(identityServerConfigurationDatabase)
    .WaitFor(identityServerGrantsDatabase)
    .WaitFor(redis);
auth.WaitFor(identityServer);
var identityServerAuthority = identityServer.GetEndpoint("http").Property(EndpointProperty.Url);
const string keycloakAuthority = "http://localhost:8080/realms/event-platform";

var payments = builder.AddProject<Projects.Payments_Api>("payments-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(redis)
    .WaitFor(redis);

var catalog = builder.AddProject<Projects.EventCatalog_Api>("catalog-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpsEndpoint(name: "https")
    .WithHttpHealthCheck("/health", endpointName: "http")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(eventCatalogDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(redis)
    .WaitFor(eventCatalogDatabase)
    .WaitFor(rabbit);

var orders = builder.AddProject<Projects.Ticketing_Api>("orders-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpsEndpoint(name: "https")
    .WithHttpHealthCheck("/health", endpointName: "http")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(ticketingDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(redis)
    .WaitFor(ticketingDatabase)
    .WaitFor(rabbit);

var reviews = builder.AddProject<Projects.Reviews_Api>("reviews-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpsEndpoint(name: "https")
    .WithHttpHealthCheck("/health", endpointName: "http")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(reviewsDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(mongo)
    .WaitFor(redis)
    .WaitFor(rabbit);

var aggregator = builder.AddProject<Projects.Aggregator>("aggregator-api")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__IdentityServer__ClientId", "aggregator_service")
    .WithEnvironment("Authentication__IdentityServer__ClientSecret", aggregatorClientSecret)
    .WithEnvironment("Authentication__IdentityServer__Scopes", "orders.read products.read reviews.read")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(orders)
    .WithReference(catalog)
    .WithReference(reviews)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(orders)
    .WaitFor(catalog)
    .WaitFor(reviews);

var apiGateway = builder.AddProject<Projects.ApiGateway>("api-gateway")
    .WithHttpEndpoint(port: 5000, name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("Authentication__IdentityServer__Authority", identityServerAuthority)
    .WithEnvironment("Authentication__IdentityServer__Issuer", "EventPlatform.Auth")
    .WithEnvironment("Authentication__IdentityServer__Audience", "EventPlatform.Api")
    .WithEnvironment("Authentication__Keycloak__Authority", keycloakAuthority)
    .WithEnvironment("Authentication__Keycloak__Audience", "EventPlatform.Api")
    .WithReference(identityServer)
    .WaitFor(identityServer)
    .WaitFor(keycloak)
    .WithReference(auth)
    .WithReference(payments)
    .WithReference(catalog)
    .WithReference(orders)
    .WithReference(reviews)
    .WithReference(aggregator)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(auth)
    .WaitFor(payments)
    .WaitFor(catalog)
    .WaitFor(orders)
    .WaitFor(reviews)
    .WaitFor(aggregator);

if (string.Equals(builder.Environment.EnvironmentName, "Development", StringComparison.OrdinalIgnoreCase))
{
    foreach (var service in new IResourceBuilder<ProjectResource>[]
        { auth, identityServer, payments, catalog, orders, reviews, aggregator, apiGateway })
    {
        service.WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("DOTNET_ENVIRONMENT", "Development");
    }
}

builder.Build().Run();
