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

  new keycloak.ClientScopeAssignments(`scopes-${clientId}`, {
    realmId: realm.id,
    clientId: client.id,
    defaultScopes: ["profile", "email", "roles", "web-origins", ...scopesForClient],
    optionalScopes: [],
  }, { provider });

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
    }, { provider });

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
      }, { provider });
    }
  }

  return client;
}

createClient("event-platform-web", ["orders.read", "products.read", "reviews.read"], {
  publicClient: true,
  redirectUris: ["http://localhost:3000/*", "http://localhost:5000/*"],
  webOrigins: ["http://localhost:3000", "http://localhost:5000"],
});
createClient("orders-api", ["orders.read", "orders.write"]);
createClient("products-api", ["products.read", "products.write"]);
createClient("reviews-api", ["reviews.read", "reviews.write"]);
createClient("payments-api", ["payments.read", "payments.process", "payments.refund"]);
createClient("aggregator-service", ["orders.read", "products.read", "reviews.read"]);

const demoPassword = stackConfig.requireSecret("demoPassword");
const demoUser = new keycloak.User("demo-user", {
  realmId: realm.id,
  username: "demo-user",
  enabled: true,
  email: "demo-user@example.test",
  emailVerified: true,
  firstName: "Demo",
  lastName: "User",
  initialPassword: { value: demoPassword, temporary: true },
}, { provider });
const demoAdmin = new keycloak.User("demo-admin", {
  realmId: realm.id,
  username: "demo-admin",
  enabled: true,
  email: "demo-admin@example.test",
  emailVerified: true,
  firstName: "Demo",
  lastName: "Admin",
  initialPassword: { value: demoPassword, temporary: true },
}, { provider });

new keycloak.UserRoles("demo-user-role-mapping", {
  realmId: realm.id,
  userId: demoUser.id,
  roleIds: [roles.user.id, roles.guest.id],
  exhaustive: true,
}, { provider });
new keycloak.UserRoles("demo-admin-role-mapping", {
  realmId: realm.id,
  userId: demoAdmin.id,
  roleIds: [roles.admin.id, roles.manager.id, roles.user.id, roles.guest.id],
  exhaustive: true,
}, { provider });

export const realmName = realm.realm;
export const openIdConfiguration = pulumi.interpolate`${providerConfig.require("url")}/realms/event-platform/.well-known/openid-configuration`;
