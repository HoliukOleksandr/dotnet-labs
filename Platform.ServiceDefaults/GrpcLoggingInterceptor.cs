using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;

namespace Platform.ServiceDefaults;

public sealed class GrpcLoggingInterceptor(ILogger<GrpcLoggingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request,
        ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var result = await continuation(request, context);
            logger.LogInformation("gRPC {Method} from {Peer} completed {Status} in {ElapsedMs} ms",
                context.Method, context.Peer, context.Status.StatusCode, timer.ElapsedMilliseconds);
            return result;
        }
        catch (RpcException ex)
        {
            logger.LogWarning(ex, "gRPC {Method} from {Peer} failed with {Status}", context.Method, context.Peer, ex.StatusCode);
            throw;
        }
    }
}
