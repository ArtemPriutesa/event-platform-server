using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Reviews.Infrastructure.Messaging;

// Частина 3.1 — Аліас <Owner>EventsConsumer для Reviews
public sealed class EventCatalogEventsConsumer(
    IConnection connection,
    IServiceScopeFactory scopes,
    ILogger<CatalogEventsConsumer> logger) : CatalogEventsConsumer(connection, scopes, logger);
