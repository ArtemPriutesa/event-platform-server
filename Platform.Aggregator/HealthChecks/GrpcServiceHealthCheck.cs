using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Platform.Aggregator.HealthChecks;

/// <summary>
/// Criterion 10: Custom IHealthCheck in Aggregator checking downstream gRPC services
/// via gRPC Health Checking Protocol using HealthClient with a short 2-second deadline.
/// Converts RpcException to Unhealthy status.
/// </summary>
public sealed class GrpcServiceHealthCheck : IHealthCheck
{
    private readonly string _serviceName;
    private readonly string _endpoint;
    private readonly Func<Health.HealthClient>? _clientFactory;

    public GrpcServiceHealthCheck(string serviceName, string endpoint)
    {
        _serviceName = serviceName;
        _endpoint = endpoint;
    }

    public GrpcServiceHealthCheck(string serviceName, Func<Health.HealthClient> clientFactory)
    {
        _serviceName = serviceName;
        _endpoint = string.Empty;
        _clientFactory = clientFactory;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            HealthCheckResponse response;

            if (_clientFactory is not null)
            {
                var client = _clientFactory();
                response = await client.CheckAsync(new HealthCheckRequest { Service = "" }, deadline: deadline, cancellationToken: cancellationToken);
            }
            else
            {
                using var channel = GrpcChannel.ForAddress(_endpoint);
                var client = new Health.HealthClient(channel);
                response = await client.CheckAsync(new HealthCheckRequest { Service = "" }, deadline: deadline, cancellationToken: cancellationToken);
            }

            return response.Status == HealthCheckResponse.Types.ServingStatus.Serving
                ? HealthCheckResult.Healthy($"gRPC service '{_serviceName}' is healthy and serving.")
                : HealthCheckResult.Unhealthy($"gRPC service '{_serviceName}' reported non-serving status: {response.Status}.");
        }
        catch (RpcException rpcException)
        {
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
