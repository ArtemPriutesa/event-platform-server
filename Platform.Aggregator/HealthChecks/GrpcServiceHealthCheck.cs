using Grpc.Core;
using Grpc.Health.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Platform.Aggregator.HealthChecks;
public sealed class GrpcServiceHealthCheck : IHealthCheck
{
    private readonly string _serviceName;
    private readonly Func<Health.HealthClient> _clientFactory;

    public GrpcServiceHealthCheck(string serviceName, Func<Health.HealthClient> clientFactory)
    {
        _serviceName = serviceName;
        _clientFactory = clientFactory;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(4);
            var client = _clientFactory();
            var response = await client.CheckAsync(
                new HealthCheckRequest { Service = "" },
                deadline: deadline,
                cancellationToken: cancellationToken);

            return response.Status == HealthCheckResponse.Types.ServingStatus.Serving
                ? HealthCheckResult.Healthy($"gRPC service '{_serviceName}' is healthy and serving.")
                : HealthCheckResult.Unhealthy($"gRPC service '{_serviceName}' reported non-serving status: {response.Status}.");
        }
        catch (RpcException rpcException)
        {
            if (rpcException.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
            {
                return HealthCheckResult.Unhealthy(
                    $"gRPC health check to '{_serviceName}' was canceled because the health check timed out.",
                    rpcException);
            }

            // Specifically converts RpcException to Unhealthy as required by the specification
            return HealthCheckResult.Unhealthy(
                $"gRPC service '{_serviceName}' unavailable: {rpcException.Status.StatusCode} - {rpcException.Status.Detail}",
                rpcException);
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy(
                $"gRPC health check to '{_serviceName}' failed with unexpected exception.",
                exception);
        }
    }
}
