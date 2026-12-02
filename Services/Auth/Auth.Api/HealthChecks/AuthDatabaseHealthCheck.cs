using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Auth.Api.Persistence;

namespace Auth.Api.HealthChecks;

public sealed class AuthDatabaseHealthCheck(ApplicationDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            await dbContext.Database.ExecuteSqlRawAsync("SELECT 1;", timeoutCts.Token);
            return HealthCheckResult.Healthy("Identity SQL Server database is healthy.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Identity database health check timed out.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Identity database health check failed.", exception);
        }
    }
}
