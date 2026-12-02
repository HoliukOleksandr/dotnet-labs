using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Net;

namespace Platform.Aggregator;

public sealed class GrpcDependencyHealthCheck(IHttpClientFactory clients) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            var checks = new[] { Check("orders-health", "http://orders-api", ct), Check("catalog-health", "http://catalog-api", ct), Check("reviews-health", "http://reviews-api", ct) };
            var states = await Task.WhenAll(checks);
            var details = new Dictionary<string, object> { ["orders"] = states[0].ToString(), ["catalog"] = states[1].ToString(), ["reviews"] = states[2].ToString() };
            return states.All(s => s == HealthCheckResponse.Types.ServingStatus.Serving)
                ? HealthCheckResult.Healthy("All gRPC dependencies are serving", data: details)
                : HealthCheckResult.Degraded("One or more gRPC dependencies are unavailable", data: details);
        }
        catch (Exception ex) when (ex is RpcException or OperationCanceledException)
        { return HealthCheckResult.Degraded("gRPC dependency health check failed", ex); }
    }

    private async Task<HealthCheckResponse.Types.ServingStatus> Check(string clientName, string address, CancellationToken ct)
    {
        var http = clients.CreateClient(clientName);
        http.DefaultRequestVersion = HttpVersion.Version20;
        http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        using var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpClient = http });
        var client = new Health.HealthClient(channel);
        return (await client.CheckAsync(new HealthCheckRequest(), deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct)).Status;
    }
}
