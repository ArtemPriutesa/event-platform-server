import * as pulumi from "@pulumi/pulumi";
import * as keycloak from "@pulumi/keycloak";

const stackConfig = new pulumi.Config();
const providerConfig = new pulumi.Config("keycloak");
const provider = new keycloak.Provider("keycloak-provider", {
  url: providerConfig.require("url"),
  username: providerConfig.require("username"),
  password: providerConfig.requireSecret("password"),
  clientId: "admin-cli",
  realm: "master",
});

const realm = new keycloak.Realm("event-platform-realm", {
  realm: "event-platform",
  enabled: true,
  displayName: "Event Platform",
  registrationAllowed: false,
  resetPasswordAllowed: true,
  rememberMe: true,
  loginWithEmailAllowed: true,
  duplicateEmailsAllowed: false,
  sslRequired: "none",
}, { provider });

const roles = Object.fromEntries(["admin", "manager", "user", "guest"].map(name => [
  name,
  new keycloak.Role(`role-${name}`, {
    realmId: realm.id,
    name,
    description: `${name} role for Event Platform authorization`,
  }, { provider }),
]));

const scopeNames = [
  "orders.read", "orders.write",
  "products.read", "products.write",
  "reviews.read", "reviews.write",
  "payments.read", "payments.process", "payments.refund",
];
const scopes = scopeNames.map((name, index) => new keycloak.openid.ClientScope(`scope-${name.replace(/\./g, "-")}`, {
  realmId: realm.id,
  name,
  description: `Permission scope ${name}`,
  includeInTokenScope: true,
  includeInOpenidProviderMetadata: true,
  guiOrder: index + 1,
}, { provider }));

const permissionsClientScope = new keycloak.openid.ClientScope("scope-authorization-permissions", {
  realmId: realm.id,
  name: "authorization-permissions",
  description: "Application permissions used by API authorization policies",
}, { provider });

new keycloak.openid.UserAttributeProtocolMapper("mapper-authorization-permissions", {
  realmId: realm.id,
  clientScopeId: permissionsClientScope.id,
  name: "authorization-permissions",
  userAttribute: "authorization.permissions",
  claimName: "authorization.permissions",
  claimValueType: "JSON",
  addToAccessToken: true,
  addToIdToken: false,
  addToTokenIntrospection: true,
  addToUserinfo: false,
}, { provider });

function createClient(clientId: string, scopesForClient: string[], options: {
  publicClient?: boolean;
  redirectUris?: string[];
  webOrigins?: string[];
} = {}) {
  const isApiResourceServer = clientId.endsWith("-api");
  const client = new keycloak.openid.Client(`client-${clientId}`, {
    realmId: realm.id,
    clientId,
    name: clientId,
    enabled: true,
    accessType: options.publicClient ? "PUBLIC" : "CONFIDENTIAL",
    fullScopeAllowed: false,
    standardFlowEnabled: options.publicClient ?? false,
    serviceAccountsEnabled: !options.publicClient,
    directAccessGrantsEnabled: false,
    validRedirectUris: options.redirectUris ?? [],
    webOrigins: options.webOrigins ?? [],
    ...(isApiResourceServer ? {
      authorization: {
        policyEnforcementMode: "ENFORCING",
        allowRemoteResourceManagement: true,
        decisionStrategy: "UNANIMOUS",
        keepDefaults: false,
      },
    } : {}),
  }, { provider });

  new keycloak.openid.AudienceProtocolMapper(`audience-${clientId}`, {
    realmId: realm.id,
    clientId: client.id,
    name: "event-platform-api-audience",
    includedCustomAudience: "EventPlatform.Api",
  }, { provider });

  new keycloak.ClientScopeAssignments(`scopes-${clientId}`, {
    realmId: realm.id,
    clientId: client.id,
    defaultScopes: ["profile", "email", "roles", "web-origins", permissionsClientScope.name, ...scopesForClient],
    optionalScopes: [],
  }, { provider, dependsOn: [permissionsClientScope, ...scopes] });

  if (isApiResourceServer) {
    const apiScopes = scopesForClient.map(scopeName => new keycloak.openid.ClientAuthorizationScope(
      `authorization-scope-${scopeName.replace(/\./g, "-")}`,
      { realmId: realm.id, resourceServerId: client.resourceServerId, name: scopeName },
      { provider },
    ));
    const resource = new keycloak.openid.ClientAuthorizationResource(`resource-${clientId}`, {
      realmId: realm.id,
      resourceServerId: client.resourceServerId,
      name: `${clientId}-resource`,
      displayName: `${clientId} API`,
      uris: ["/*"],
      scopes: apiScopes.map(scope => scope.name),
    }, { provider, dependsOn: apiScopes });

    const rolePolicy = (roleName: string) => new keycloak.openid.ClientRolePolicy(
      `policy-${clientId}-${roleName}`,
      {
        realmId: realm.id,
        resourceServerId: client.resourceServerId,
        name: `${clientId}-${roleName}-role-policy`,
        type: "role",
        decisionStrategy: "UNANIMOUS",
        roles: [{ id: roles[roleName].id, required: true }],
      },
      { provider },
    );
    const policies: Record<string, ReturnType<typeof rolePolicy>> = {};
    for (const roleName of ["admin", "manager", "user", "guest"]) {
      policies[roleName] = rolePolicy(roleName);
    }

    const allowedRoles = (scopeName: string) => {
      if (scopeName.startsWith("payments.")) return ["admin"];
      if (scopeName.endsWith(".read")) return ["admin", "manager", "user", "guest"];
      return ["admin", "manager"];
    };

    for (const scopeName of scopesForClient) {
      new keycloak.openid.ClientAuthorizationPermission(`permission-${clientId}-${scopeName.replace(/\./g, "-")}`, {
        realmId: realm.id,
        resourceServerId: client.resourceServerId,
        name: `${clientId}-${scopeName}-permission`,
        type: "scope",
        resources: [resource.id],
        scopes: [scopeName],
        policies: allowedRoles(scopeName).map(roleName => policies[roleName].id),
        decisionStrategy: "AFFIRMATIVE",
      }, { provider, dependsOn: apiScopes });
    }
  }

  return client;
}

const webClient = createClient("event-platform-web", ["orders.read", "products.read", "reviews.read"], {
  publicClient: true,
  redirectUris: ["http://localhost:3000/*", "http://localhost:5000/*"],
  webOrigins: ["http://localhost:3000", "http://localhost:5000"],
});
const ordersClient = createClient("orders-api", ["orders.read", "orders.write"]);
const productsClient = createClient("products-api", ["products.read", "products.write"]);
const reviewsClient = createClient("reviews-api", ["reviews.read", "reviews.write"]);
const paymentsClient = createClient("payments-api", ["payments.read", "payments.process", "payments.refund"]);
const aggregatorClient = createClient("aggregator-service", ["orders.read", "products.read", "reviews.read"]);

const demoPassword = stackConfig.requireSecret("demoPassword");
const userPermissions = {
  admin: scopeNames,
  manager: scopeNames.filter(name => !name.startsWith("payments.")),
  user: scopeNames.filter(name => name.endsWith(".read") && !name.startsWith("payments.")),
  guest: scopeNames.filter(name => name.endsWith(".read") && !name.startsWith("payments.")),
};
const testUsers = Object.entries(userPermissions).map(([roleName, permissions]) => {
  const username = `demo-${roleName}`;
  const user = new keycloak.User(`user-${roleName}`, {
    realmId: realm.id,
    username,
    enabled: true,
    email: `${username}@example.test`,
    emailVerified: true,
    firstName: "Demo",
    lastName: roleName,
    attributes: {
      "authorization.permissions": JSON.stringify(permissions),
    },
    initialPassword: { value: demoPassword, temporary: false },
  }, { provider });

  new keycloak.UserRoles(`user-${roleName}-role-mapping`, {
    realmId: realm.id,
    userId: user.id,
    roleIds: [roles[roleName].id],
    exhaustive: true,
  }, { provider });
  return user;
});

export const realmName = realm.realm;
export const openIdConfiguration = pulumi.interpolate`${providerConfig.require("url")}/realms/event-platform/.well-known/openid-configuration`;
export const clientIds = {
  web: webClient.clientId,
  orders: ordersClient.clientId,
  products: productsClient.clientId,
  reviews: reviewsClient.clientId,
  payments: paymentsClient.clientId,
  aggregator: aggregatorClient.clientId,
};
export const testUsernames = testUsers.map(user => user.username);
export const aggregatorClientSecret = aggregatorClient.clientSecret;
