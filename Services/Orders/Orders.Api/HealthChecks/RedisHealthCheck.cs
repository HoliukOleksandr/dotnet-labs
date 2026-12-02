using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Orders.Api.HealthChecks;

public sealed class RedisHealthCheck(IDistributedCache cache) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try { await cache.GetAsync("health:orders", ct); return HealthCheckResult.Healthy("Redis reachable"); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return HealthCheckResult.Degraded("Redis unavailable; database fallback is active", ex); }
    }
}
