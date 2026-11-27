using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

const string postgresPasswordName = "postgres-password";
var postgresPasswordValue = builder.Configuration[$"Parameters:{postgresPasswordName}"];
if (string.IsNullOrWhiteSpace(postgresPasswordValue))
    throw new InvalidOperationException("Set the Parameters:postgres-password user secret before starting AppHost.");
var postgresPassword = builder.AddParameter(postgresPasswordName, postgresPasswordValue, secret: true);
var postgres = builder.AddPostgres("postgres", password: postgresPassword)
    .WithDataVolume("event-platform-laba7-postgres-data");
var eventCatalogDatabase = postgres.AddDatabase("EventCatalog", "event_catalog");
var ticketingDatabase = postgres.AddDatabase("Ticketing", "ticketing");
var keycloakDatabase = postgres.AddDatabase("Keycloak", "keycloak");

const string mongoPasswordName = "mongo-password";
var mongoPasswordValue = builder.Configuration[$"Parameters:{mongoPasswordName}"];
if (string.IsNullOrWhiteSpace(mongoPasswordValue))
    throw new InvalidOperationException("Set the Parameters:mongo-password user secret before starting AppHost.");
var mongoPassword = builder.AddParameter(mongoPasswordName, mongoPasswordValue, secret: true);
var mongoUsername = builder.AddParameter("mongo-username", "admin");
var mongo = builder.AddMongoDB("mongo", userName: mongoUsername, password: mongoPassword)
    .WithDataVolume("event-platform-laba7-mongo-data");
var reviewsDatabase = mongo.AddDatabase("Reviews", "event_platform_payments");
var redis = builder.AddRedis("redis")
    .WithDataVolume("event-platform-laba7-redis-data");

// SQL Server for Auth.Api (IdentityDb)
var sqlPassword = builder.AddParameter("sql-password", secret: true);
var sqlServer = builder.AddSqlServer("sqlserver", password: sqlPassword)
    .WithDataVolume("event-platform-identity-sql-data");
var identityDatabase = sqlServer.AddDatabase("IdentityDb");
var identityServerConfigurationDatabase = sqlServer.AddDatabase("IdentityServerConfigurationDb");
var identityServerGrantsDatabase = sqlServer.AddDatabase("IdentityServerGrantsDb");

var jwtSecret = builder.AddParameter("jwt-secret", secret: true);
var keycloakAdminPassword = builder.AddParameter("keycloak-admin-password", secret: true);

var keycloakRealmPath = Path.GetFullPath(Path.Combine(
    builder.Environment.ContentRootPath, "..", "infra", "keycloak", "realm"));
builder.AddContainer("keycloak", "quay.io/keycloak/keycloak", "26.2")
    .WithArgs("start-dev", "--import-realm")
    .WithHttpEndpoint(port: 8080, targetPort: 8080, name: "http")
    .WithEnvironment("KC_DB", "postgres")
    .WithEnvironment("KC_DB_URL", "jdbc:postgresql://postgres:5432/keycloak")
    .WithEnvironment("KC_DB_USERNAME", "postgres")
    .WithEnvironment("KC_DB_PASSWORD", postgresPassword)
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", keycloakAdminPassword)
    .WithBindMount(keycloakRealmPath, "/opt/keycloak/data/import", isReadOnly: true)
    .WithReference(keycloakDatabase)
    .WaitFor(postgres);

// Частина 1.1 — RabbitMQ брокер із volume та Management Plugin (порт 15672)
var rabbit = builder.AddRabbitMQ("messaging").WithDataVolume().WithManagementPlugin();

var auth = builder.AddProject<Projects.Auth_Api>("auth-api")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(identityDatabase)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(identityDatabase);

var identityServer = builder.AddProject<Projects.IdentityServer>("identity-server")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithEnvironment("JwtSettings__Issuer", "EventPlatform.Auth")
    .WithEnvironment("JwtSettings__Audience", "EventPlatform.Api")
    .WithReference(identityDatabase)
    .WithReference(identityServerConfigurationDatabase)
    .WithReference(identityServerGrantsDatabase)
    .WaitFor(identityDatabase)
    .WaitFor(identityServerConfigurationDatabase)
    .WaitFor(identityServerGrantsDatabase);

var payments = builder.AddProject<Projects.Payments_Api>("payments-api")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(redis)
    .WaitFor(redis);

var catalog = builder.AddProject<Projects.EventCatalog_Api>("catalog-api")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(eventCatalogDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(redis)
    .WaitFor(eventCatalogDatabase)
    .WaitFor(rabbit);

var orders = builder.AddProject<Projects.Ticketing_Api>("orders-api")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(ticketingDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(redis)
    .WaitFor(ticketingDatabase)
    .WaitFor(rabbit);

var reviews = builder.AddProject<Projects.Reviews_Api>("reviews-api")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(reviewsDatabase)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(redis)
    .WaitFor(reviewsDatabase)
    .WaitFor(rabbit);

var aggregator = builder.AddProject<Projects.Aggregator>("aggregator-api")
    .WithHttpHealthCheck("/health")
    .WithReference(orders)
    .WithReference(catalog)
    .WithReference(reviews)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(orders)
    .WaitFor(catalog)
    .WaitFor(reviews);

builder.AddProject<Projects.ApiGateway>("api-gateway")
    .WithHttpEndpoint(port: 5000, name: "http")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("JwtSettings__SecretKey", jwtSecret)
    .WithReference(auth)
    .WithReference(identityServer)
    .WithReference(payments)
    .WithReference(catalog)
    .WithReference(orders)
    .WithReference(reviews)
    .WithReference(aggregator)
    .WithReference(redis)
    .WaitFor(redis)
    .WaitFor(auth)
    .WaitFor(identityServer)
    .WaitFor(payments)
    .WaitFor(catalog)
    .WaitFor(orders)
    .WaitFor(reviews)
    .WaitFor(aggregator);

builder.Build().Run();
