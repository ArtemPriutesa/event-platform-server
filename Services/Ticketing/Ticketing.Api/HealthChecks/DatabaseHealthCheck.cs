using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Ticketing.Dal.Persistence;

namespace Ticketing.Api.HealthChecks;
public sealed class DatabaseHealthCheck(TicketingDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var canConnect = await dbContext.Database.CanConnectAsync(timeoutCts.Token);
            return canConnect
                ? HealthCheckResult.Healthy("Ticketing database connection is healthy.")
                : HealthCheckResult.Unhealthy("Cannot connect to Ticketing database.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Ticketing database health check failed.", exception);
        }
    }
}
