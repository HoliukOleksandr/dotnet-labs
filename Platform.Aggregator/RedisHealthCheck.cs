using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Platform.Aggregator;

public sealed class RedisHealthCheck(IDistributedCache cache) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try { await cache.GetAsync("health:aggregator", ct); return HealthCheckResult.Healthy("Redis reachable"); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return HealthCheckResult.Degraded("Redis unavailable; aggregation continues", ex); }
    }
}
