using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Reviews.Application.Common.Behaviors;

public interface ICacheableQuery { string CacheKey { get; } }
public interface IInvalidateReviewCache { }

public sealed class CacheBehavior<TRequest, TResponse>(IMemoryCache memory, IDistributedCache distributed,
    ILogger<CacheBehavior<TRequest, TResponse>> logger) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly Meter Meter = new("Reviews.Cache");
    private static readonly Counter<long> Hits = Meter.CreateCounter<long>("cache.hits");
    private static readonly Counter<long> Misses = Meter.CreateCounter<long>("cache.misses");
    private static readonly ActivitySource Source = new("Reviews.Application");

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (request is IInvalidateReviewCache)
        {
            var result = await next();
            memory.Remove("reviews:query-version");
            try { await distributed.RemoveAsync("reviews:query-version", ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review cache invalidation unavailable"); }
            return result;
        }
        if (request is not ICacheableQuery query) return await next();

        using var activity = Source.StartActivity("reviews.cache.lookup");
        var version = memory.Get<string>("reviews:query-version");
        if (version is null)
        {
            try { version = await distributed.GetStringAsync("reviews:query-version", ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review Redis read unavailable; using local cache"); }
            version ??= Guid.NewGuid().ToString("N");
            try { await distributed.SetStringAsync("reviews:query-version", version, new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromDays(1) }, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review Redis version initialization unavailable"); }
            memory.Set("reviews:query-version", version, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromDays(1)));
        }
        else
        {
            try
            {
                var sharedVersion = await distributed.GetStringAsync("reviews:query-version", ct);
                if (sharedVersion is not null && sharedVersion != version)
                { version = sharedVersion; memory.Set("reviews:query-version", version, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromDays(1))); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review Redis version check unavailable"); }
        }
        var key = $"{query.CacheKey}:v{version}";
        if (memory.TryGetValue<TResponse>(key, out var local) && local is not null) { Hits.Add(1, new KeyValuePair<string, object?>("cache.level", "memory")); return local; }
        try
        {
            var json = await distributed.GetStringAsync(key, ct);
            if (json is not null)
            {
                var value = JsonSerializer.Deserialize<TResponse>(json)!;
                memory.Set(key, value, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(45)));
                Hits.Add(1, new KeyValuePair<string, object?>("cache.level", "redis"));
                return value;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review Redis read unavailable; querying MongoDB"); }
        Misses.Add(1, new KeyValuePair<string, object?>("cache.level", "all"));
        var response = await next();
        memory.Set(key, response, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(45)));
        try { await distributed.SetStringAsync(key, JsonSerializer.Serialize(response),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60) }, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Review Redis write unavailable; cached in memory only"); }
        return response;
    }
}
