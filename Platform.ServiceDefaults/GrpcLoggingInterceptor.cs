using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace Platform.ServiceDefaults;

public sealed class GrpcLoggingInterceptor(ILogger<GrpcLoggingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var started = Stopwatch.GetTimestamp();
        var correlationId = context.RequestHeaders.GetValue("x-correlation-id");
        if (!CorrelationIdMiddleware.IsValidCorrelationId(correlationId))
        {
            correlationId = Guid.NewGuid().ToString("N");
        }

        var previous = CorrelationIdAmbient.Value;
        CorrelationIdAmbient.Value = correlationId;

        try
        {
            using (LogContext.PushProperty("CorrelationId", correlationId))
            {
                var response = await continuation(request, context);
                logger.LogInformation(
                    "gRPC call {Method} from {Peer} completed with {StatusCode} in {ElapsedMs} ms",
                    context.Method, context.Peer, StatusCode.OK, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return response;
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "gRPC call {Method} from {Peer} cancelled by caller after {ElapsedMs} ms",
                context.Method, context.Peer, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw new RpcException(new Status(StatusCode.Cancelled, "Request was cancelled by the client."));
        }
        catch (RpcException exception)
        {
            logger.LogWarning(exception,
                "gRPC call {Method} from {Peer} failed with {StatusCode} after {ElapsedMs} ms",
                context.Method, context.Peer, exception.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception,
                "gRPC call {Method} from {Peer} failed with {StatusCode} after {ElapsedMs} ms",
                context.Method, context.Peer, StatusCode.Internal, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
        finally
        {
            CorrelationIdAmbient.Value = previous;
        }
    }
}
