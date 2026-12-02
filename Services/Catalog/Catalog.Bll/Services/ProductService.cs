using AutoMapper;
using Catalog.Bll.Dtos;
using Catalog.Bll.Specifications;
using Catalog.Dal.Abstractions;
using Catalog.Domain.Entities;
using Catalog.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.Distributed;
using System.Diagnostics.Metrics;
using System.Text.Json;

namespace Catalog.Bll.Services;

/// <summary>Сервіс не працює з EF напряму — лише через репозиторії та Unit of Work.</summary>
public sealed class ProductService(IUnitOfWork uow, IMapper mapper, ILogger<ProductService> logger,
    IMemoryCache? memoryCache = null, IDistributedCache? distributedCache = null) : IProductService
{
    private static readonly System.Diagnostics.ActivitySource ActivitySource = new("Catalog.Bll");
    private static readonly Meter CacheMeter = new("Catalog.Cache");
    private static readonly Counter<long> CacheHits = CacheMeter.CreateCounter<long>("cache.hits");
    private static readonly Counter<long> CacheMisses = CacheMeter.CreateCounter<long>("cache.misses");
    private static readonly Histogram<double> CacheDuration = CacheMeter.CreateHistogram<double>("cache.operation.duration", "ms");
    public async Task<PagedResult<ProductDto>> GetListAsync(ProductQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        // totalCount рахує БД за тими самими критеріями, але без Skip/Take
        var total = await uow.Products.CountAsync(new ProductsCountSpec(query), ct);
        var items = await uow.Products.ListAsync(new ProductsFilterSpec(query, page, pageSize), ct);

        return new PagedResult<ProductDto>(mapper.Map<List<ProductDto>>(items), total, page, pageSize);
    }

    public async Task<ProductDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        using var activity = ActivitySource.StartActivity("catalog.product.get");
        activity?.SetTag("product.id", id);
        var key = $"catalog:product:{id}";
        var timer = System.Diagnostics.Stopwatch.StartNew();
        if (memoryCache?.TryGetValue(key, out ProductDto? local) == true && local is not null)
        { CacheHits.Add(1, new KeyValuePair<string, object?>("cache.level", "memory")); return local; }
        if (distributedCache is not null)
        {
            try
            {
                var json = await distributedCache.GetStringAsync(key, ct);
                if (json is not null)
                {
                    var cached = JsonSerializer.Deserialize<ProductDto>(json)!;
                    memoryCache?.Set(key, cached, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
                    CacheHits.Add(1, new KeyValuePair<string, object?>("cache.level", "redis"));
                    CacheDuration.Record(timer.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("cache.operation", "read"));
                    return cached;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Redis cache read failed for product {ProductId}; falling back to database", id); }
        }
        CacheMisses.Add(1, new KeyValuePair<string, object?>("cache.level", "all"));
        var product = mapper.Map<ProductDto>(await GetOrThrowAsync(id, ct));
        memoryCache?.Set(key, product, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
        if (distributedCache is not null)
        {
            try { await distributedCache.SetStringAsync(key, JsonSerializer.Serialize(product),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) }, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Redis cache write failed for product {ProductId}; continuing with memory cache", id); }
        }
        CacheDuration.Record(timer.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("cache.operation", "read"));
        return product;
    }

    public async Task<ProductDetailsDto> GetDetailsAsync(long id, CancellationToken ct = default)
    {
        var product = await uow.Products.GetWithDetailsAsync(id, ct)      // Eager Loading
                      ?? throw new EntityNotFoundException($"Product {id} not found");
        return mapper.Map<ProductDetailsDto>(product);
    }

    public async Task<IReadOnlyList<ProductDto>> GetLowStockAsync(int threshold, CancellationToken ct = default)
    {
        var items = await uow.Products.ListAsync(new LowStockProductsSpec(threshold), ct);
        return mapper.Map<List<ProductDto>>(items);
    }

    public async Task<ProductDto> CreateAsync(CreateProductDto input, CancellationToken ct = default)
    {
        using var activity = ActivitySource.StartActivity("catalog.product.create");
        // правило, якому потрібні дані з БД, перевіряє сервіс; правила сутності — сама сутність
        if (await uow.Products.ExistsBySkuAsync(input.Sku, ct))
            throw new ConflictException($"Product with SKU '{input.Sku}' already exists");

        var product = new Product(input.Name, input.Sku, input.Price);
        await uow.Products.AddAsync(product, ct);
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(product.Id, ct);
        logger.LogInformation("Product {ProductId} created with SKU {Sku}", product.Id, product.Sku);
        return mapper.Map<ProductDto>(product);
    }

    public async Task<ProductDto> ChangePriceAsync(long id, ChangePriceDto input, CancellationToken ct = default)
    {
        var product = await GetOrThrowAsync(id, ct);
        product.ChangePrice(input.Price);
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(id, ct);
        return mapper.Map<ProductDto>(product);
    }

    public async Task<ProductDto> AddStockAsync(long id, int quantity, CancellationToken ct = default)
    {
        var product = await GetOrThrowAsync(id, ct);
        product.AddStock(quantity);
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(id, ct);
        return mapper.Map<ProductDto>(product);
    }

    public async Task<ProductDto> RemoveStockAsync(long id, int quantity, CancellationToken ct = default)
    {
        var product = await GetOrThrowAsync(id, ct);
        product.RemoveStock(quantity);                // недостатній залишок -> DomainException -> 409
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(id, ct);
        return mapper.Map<ProductDto>(product);
    }

    public async Task AssignCategoryAsync(long id, AssignCategoryDto input, CancellationToken ct = default)
    {
        _ = await uow.Products.GetByIdAsync(id, ct)
            ?? throw new EntityNotFoundException($"Product {id} not found");
        var category = await uow.Categories.GetByIdAsync(input.CategoryId, ct)
                       ?? throw new EntityNotFoundException($"Category {input.CategoryId} not found");

        if (await uow.ProductCategories.GetByIdAsync((id, input.CategoryId), ct) is not null)
            throw new ConflictException($"Product {id} is already in category '{category.Name}'");
        if (input.IsPrimary && await uow.ProductCategories.HasPrimaryAsync(id, ct))
            throw new ConflictException($"Product {id} already has a primary category");

        await uow.ProductCategories.AddAsync(new ProductCategory
        {
            ProductId = id,
            CategoryId = category.Id,
            AddedAt = DateTime.UtcNow,
            IsPrimary = input.IsPrimary
        }, ct);
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var product = await GetOrThrowAsync(id, ct);
        uow.Products.Delete(product);
        await uow.SaveChangesAsync(ct);
        await InvalidateAsync(id, ct);
    }

    private async Task<Product> GetOrThrowAsync(long id, CancellationToken ct)
        => await uow.Products.GetByIdAsync(id, ct)
           ?? throw new EntityNotFoundException($"Product {id} not found");

    private async Task InvalidateAsync(long id, CancellationToken ct)
    {
        var key = $"catalog:product:{id}";
        memoryCache?.Remove(key);
        if (distributedCache is null) return;
        try { await distributedCache.RemoveAsync(key, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { logger.LogWarning(ex, "Redis invalidation failed for product {ProductId}", id); }
    }
}
