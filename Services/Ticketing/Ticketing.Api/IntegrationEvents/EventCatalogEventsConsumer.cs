using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Ticketing.Api.IntegrationEvents;

// Частина 3.1 — Аліас <Owner>EventsConsumer
public sealed class EventCatalogEventsConsumer(
    IConnection connection,
    IServiceScopeFactory scopes,
    ILogger<CatalogEventsConsumer> logger) : CatalogEventsConsumer(connection, scopes, logger);
