using System.Diagnostics;
using System.Text.Json;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Grpc.Core;
using Catalog.Api.Protos;
using Orders.Api.Protos;
using Reviews.WebApi.Protos;
using Platform.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddRedisClient("cache", settings => settings.DisableHealthChecks = true);
builder.Services.AddStackExchangeRedisCache(o => o.Configuration = builder.Configuration.GetConnectionString("cache"));
builder.Services.AddMemoryCache(o => o.SizeLimit = 10_000);
builder.Services.AddHttpClient<CatalogHttpClient>(c => c.BaseAddress = new Uri("http://catalog-api"));
builder.Services.AddHttpClient<ReviewsHttpClient>(c => c.BaseAddress = new Uri("http://reviews-api"));
builder.Services.AddHttpClient<OrdersHttpClient>(c => c.BaseAddress = new Uri("http://orders-api"));
builder.Services.AddGrpcClient<ProductRpc.ProductRpcClient>(o => o.Address = new Uri("http://catalog-api"));
builder.Services.AddGrpcClient<ReviewRpc.ReviewRpcClient>(o => o.Address = new Uri("http://reviews-api"));
builder.Services.AddGrpcClient<OrderRpc.OrderRpcClient>(o => o.Address = new Uri("http://orders-api"));
builder.Services.AddHttpClient("orders-health", c => c.BaseAddress = new Uri("http://orders-api"));
builder.Services.AddHttpClient("catalog-health", c => c.BaseAddress = new Uri("http://catalog-api"));
builder.Services.AddHttpClient("reviews-health", c => c.BaseAddress = new Uri("http://reviews-api"));
builder.Services.AddHealthChecks().AddCheck<Platform.Aggregator.GrpcDependencyHealthCheck>("grpc-dependencies", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));
builder.Services.AddHealthChecks().AddCheck<Platform.Aggregator.RedisHealthCheck>("redis", failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
var app = builder.Build();
app.MapDefaultEndpoints();

app.MapGet("/api/overview/products/{id:long}", async (long id, long? orderId, ProductRpc.ProductRpcClient products,
    ReviewRpc.ReviewRpcClient reviewsClient, OrderRpc.OrderRpcClient ordersClient,
    IDistributedCache cache, IMemoryCache memory, ILogger<Program> logger, HttpContext http, CancellationToken ct) =>
{
    var key = $"overview:product:{id}:order:{orderId?.ToString() ?? "none"}";
    var correlation = http.Request.Headers[Platform.ServiceDefaults.CorrelationIdMiddleware.HeaderName].ToString();
    if (memory.TryGetValue<string>(key, out var l1)) return Results.Content(l1, "application/json");
    string? cached = null;
    try { cached = await cache.GetStringAsync(key, ct); } catch (Exception ex) { logger.LogWarning(ex, "Redis read failed; continuing without distributed cache"); }
    if (cached is not null) { memory.Set(key, cached, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(20))); return Results.Content(cached, "application/json"); }

    var metadata = new Metadata { { Platform.ServiceDefaults.CorrelationIdMiddleware.HeaderName, correlation } };
    var productTask = RetryGrpc(() => products.GetProductAsync(new ProductLookup { Id = id }, metadata, cancellationToken: ct).ResponseAsync, retries: 2)
        .ContinueWith<object?>(t => t.GetAwaiter().GetResult(), ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    var reviewTask = RetryGrpc(() => reviewsClient.GetProductReviewsAsync(new ReviewsLookup { ProductId = id, PageSize = 5 }, metadata, cancellationToken: ct).ResponseAsync, retries: 0)
        .ContinueWith<object?>(t => t.GetAwaiter().GetResult(), ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    var orderTask = orderId is > 0
        ? RetryGrpc(() => ordersClient.GetOrderAsync(new OrderLookup { Id = orderId.Value }, metadata, cancellationToken: ct).ResponseAsync, retries: 2)
            .ContinueWith(t => (object?)t.Result, ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)
        : Task.FromResult<object?>(null);
    var results = await Task.WhenAll(AsResult(productTask), AsResult(reviewTask), AsResult(orderTask));
    var warnings = new List<string>();
    object? catalog = results[0].Value;
    object? reviews = results[1].Value;
    object? order = results[2].Value;
    if (results[0].Error is not null) warnings.Add("catalog unavailable");
    if (results[1].Error is not null) warnings.Add("reviews unavailable");
    if (orderId is > 0 && results[2].Error is not null) warnings.Add("orders unavailable");
    var payload = System.Text.Json.JsonSerializer.Serialize(new { productId = id, catalog, reviews, order, warnings });
    memory.Set(key, payload, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(20)));
    try { await cache.SetStringAsync(key, payload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) }, ct); }
    catch (Exception ex) { logger.LogWarning(ex, "Redis write failed; using in-memory cache only"); }
    logger.LogInformation("Aggregated product overview {ProductId} with {WarningCount} warnings", id, warnings.Count);
    return Results.Content(payload, "application/json");
});

app.MapGet("/api/overview-http/products/{id:long}", async (long id, CatalogHttpClient catalogClient,
    ReviewsHttpClient reviewsClient, CancellationToken ct) =>
{
    var catalogTask = Capture(() => catalogClient.GetProductAsync(id, ct));
    var reviewsTask = Capture(() => reviewsClient.GetByProductAsync(id, ct));
    var results = await Task.WhenAll(catalogTask, reviewsTask);
    var warnings = new List<string>();
    if (results[0].Error is not null) warnings.Add("catalog unavailable");
    if (results[1].Error is not null) warnings.Add("reviews unavailable");
    return Results.Ok(new { productId = id, catalog = results[0].Value, reviews = results[1].Value, warnings });
});
app.Run();

static async Task<T> RetryGrpc<T>(Func<Task<T>> call, int retries)
{
    for (var attempt = 0; ; attempt++)
    {
        try { return await call().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (RpcException ex) when ((ex.StatusCode is StatusCode.Unavailable or StatusCode.ResourceExhausted or StatusCode.DeadlineExceeded) && attempt < retries)
        { await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1))); }
        catch (TimeoutException) when (attempt < retries)
        { await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1))); }
    }
}

static async Task<(T? Value, Exception? Error)> AsResult<T>(Task<T> task)
{
    try { return (await task, null); }
    catch (Exception ex) { return (default, ex); }
}

static async Task<(T? Value, Exception? Error)> Capture<T>(Func<Task<T>> call)
{
    try { return (await call(), null); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
    { return (default, ex); }
}

public sealed class CatalogHttpClient(HttpClient client)
{
    public Task<JsonElement> GetProductAsync(long id, CancellationToken ct) => client.GetFromJsonAsync<JsonElement>($"/api/products/{id}", ct)!;
}

public sealed class ReviewsHttpClient(HttpClient client)
{
    public Task<JsonElement> GetByProductAsync(long id, CancellationToken ct) => client.GetFromJsonAsync<JsonElement>($"/api/reviews?productId={id}&page=1&pageSize=5", ct)!;
}

public sealed class OrdersHttpClient(HttpClient client)
{
    public Task<JsonElement> GetOrderAsync(long id, CancellationToken ct) => client.GetFromJsonAsync<JsonElement>($"/api/orders/{id}", ct)!;
}
