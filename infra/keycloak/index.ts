import * as pulumi from "@pulumi/pulumi";
import * as docker from "@pulumi/docker";

const config = new pulumi.Config();
const dbPassword = config.requireSecret("databasePassword");
const adminPassword = config.requireSecret("adminPassword");
const network = new docker.Network("identity-network", { name: "event-platform-identity" });
const data = new docker.Volume("keycloak-postgres-data", { name: "event-platform-keycloak-db" });

const database = new docker.Container("keycloak-database", {
  name: "event-platform-keycloak-db",
  image: "postgres:16-alpine",
  envs: ["POSTGRES_DB=keycloak", "POSTGRES_USER=keycloak", pulumi.interpolate`POSTGRES_PASSWORD=${dbPassword}`],
  networksAdvanced: [{ name: network.name }],
  volumes: [{ volumeName: data.name, containerPath: "/var/lib/postgresql/data" }],
  restart: "unless-stopped",
});

const server = new docker.Container("keycloak", {
  name: "event-platform-keycloak",
  image: "quay.io/keycloak/keycloak:26.2",
  command: ["start-dev", "--import-realm"],
  envs: [
    "KC_DB=postgres",
    "KC_DB_URL=jdbc:postgresql://event-platform-keycloak-db:5432/keycloak",
    "KC_DB_USERNAME=keycloak",
    pulumi.interpolate`KC_DB_PASSWORD=${dbPassword}`,
    "KC_BOOTSTRAP_ADMIN_USERNAME=admin",
    pulumi.interpolate`KC_BOOTSTRAP_ADMIN_PASSWORD=${adminPassword}`,
  ],
  networksAdvanced: [{ name: network.name }],
  ports: [{ internal: 8080, external: config.getNumber("port") ?? 8080 }],
  volumes: [{ hostPath: "./realm", containerPath: "/opt/keycloak/data/import", readOnly: true }],
  restart: "unless-stopped",
}, { dependsOn: [database] });

export const url = pulumi.interpolate`http://localhost:${server.ports.apply(ports => ports[0].external)}`;
