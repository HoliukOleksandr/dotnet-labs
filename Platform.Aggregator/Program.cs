using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Platform.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddRedisDistributedCache("cache");
builder.Services.AddHttpClient("orders", c => c.BaseAddress = new Uri("http://orders-api"));
builder.Services.AddHttpClient("catalog", c => c.BaseAddress = new Uri("http://catalog-api"));
builder.Services.AddHttpClient("reviews", c => c.BaseAddress = new Uri("http://reviews-api"));
var app = builder.Build();
app.MapDefaultEndpoints();

app.MapGet("/api/overview/products/{id:long}", async (long id, IHttpClientFactory factory,
    IDistributedCache cache, ILogger<Program> logger, CancellationToken ct) =>
{
    var key = $"overview:product:{id}";
    var cached = await cache.GetStringAsync(key, ct);
    if (cached is not null) return Results.Content(cached, "application/json");
    var clients = factory;
    var catalogTask = Fetch(clients.CreateClient("catalog"), $"/api/products/{id}", ct);
    var reviewsTask = Fetch(clients.CreateClient("reviews"), $"/api/reviews?productId={id}&page=1&pageSize=5", ct);
    var results = await Task.WhenAll(catalogTask, reviewsTask);
    var warnings = new List<string>();
    object? catalog = results[0].Value;
    object? reviews = results[1].Value;
    if (results[0].Error is not null) warnings.Add("catalog unavailable");
    if (results[1].Error is not null) warnings.Add("reviews unavailable");
    var payload = System.Text.Json.JsonSerializer.Serialize(new { productId = id, catalog, reviews, warnings });
    if (warnings.Count == 0)
        await cache.SetStringAsync(key, payload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) }, ct);
    logger.LogInformation("Aggregated product overview {ProductId} with {WarningCount} warnings", id, warnings.Count);
    return Results.Content(payload, "application/json");
});
app.Run();

static async Task<(JsonElement? Value, Exception? Error)> Fetch(HttpClient client, string path, CancellationToken ct)
{
    try { return (await client.GetFromJsonAsync<JsonElement>(path, ct), null); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    { return (null, ex); }
}
