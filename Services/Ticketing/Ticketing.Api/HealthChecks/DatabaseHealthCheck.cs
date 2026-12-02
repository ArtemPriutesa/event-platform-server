using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Ticketing.Dal.Persistence;

namespace Ticketing.Api.HealthChecks;
public sealed class DatabaseHealthCheck(TicketingDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            await dbContext.Database.ExecuteSqlRawAsync("SELECT 1;", timeoutCts.Token);
            return HealthCheckResult.Healthy("Ticketing database connection is healthy.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Ticketing database health check timed out.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Ticketing database health check failed.", exception);
        }
    }
}
