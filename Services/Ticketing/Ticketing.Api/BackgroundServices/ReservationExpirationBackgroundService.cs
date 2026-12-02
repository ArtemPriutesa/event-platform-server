using Platform.ServiceDefaults.Caching;
using Ticketing.Bll.Services;

namespace Ticketing.Api.BackgroundServices;

public sealed class ReservationExpirationBackgroundService(
    IServiceScopeFactory scopeFactory,
    IHybridCache cache,
    ILogger<ReservationExpirationBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var ticketingService = scope.ServiceProvider.GetRequiredService<ITicketingService>();
                var affectedTicketTypeIds = await ticketingService.ExpireStaleReservationsAsync(stoppingToken);
                if (affectedTicketTypeIds.Count > 0)
                {
                    var tasks = affectedTicketTypeIds
                        .Select(id => cache.RemoveAsync($"catalog:product:{id}", "reservation expired", stoppingToken))
                        .Append(cache.RemoveAsync("catalog:products:list", "reservation expired", stoppingToken));
                    await Task.WhenAll(tasks);

                    logger.LogInformation(
                        "Expired stale reservations and released inventory for {Count} ticket types.",
                        affectedTicketTypeIds.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to expire stale reservations.");
            }
        }
    }
}
