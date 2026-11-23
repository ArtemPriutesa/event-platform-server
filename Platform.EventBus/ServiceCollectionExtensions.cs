using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.EventBus.Abstractions;
using Platform.EventBus.Publishing;

namespace Platform.EventBus;

// Частина 2.2 — Метод розширення для реєстрації IEventPublisher у DI
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddEventPublisher(this IServiceCollection services)
    {
        services.TryAddSingleton<IEventPublisher, RabbitMqEventPublisher>();
        return services;
    }
}
