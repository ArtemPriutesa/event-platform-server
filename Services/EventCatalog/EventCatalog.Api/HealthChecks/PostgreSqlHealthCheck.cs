using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace EventCatalog.Api.HealthChecks;
public sealed class PostgreSqlHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            await using var connection = await dataSource.OpenConnectionAsync(timeoutCts.Token);
            await using var command = new NpgsqlCommand("SELECT 1;", connection);
            var result = await command.ExecuteScalarAsync(timeoutCts.Token);

            return result is not null
                ? HealthCheckResult.Healthy("PostgreSQL database connection is healthy.")
                : HealthCheckResult.Unhealthy("PostgreSQL returned an empty response.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL database check timed out.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL database check failed.", exception);
        }
    }
}
