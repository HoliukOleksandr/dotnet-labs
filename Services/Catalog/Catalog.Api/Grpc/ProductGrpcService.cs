using Catalog.Api.Protos;
using Catalog.Bll.Services;
using Grpc.Core;

namespace Catalog.Api.Grpc;

public sealed class ProductGrpcService(IProductService products) : ProductRpc.ProductRpcBase
{
    public override async Task<ProductMessage> GetProduct(ProductLookup request, ServerCallContext context)
    {
        try
        {
            var p = await products.GetByIdAsync(request.Id, context.CancellationToken);
            return new ProductMessage { Id = p.Id, Name = p.Name, Sku = p.Sku, Price = (double)p.Price,
                AvailableStock = p.AvailableStock, IsActive = p.IsActive };
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("NotFound", StringComparison.Ordinal))
        { throw new RpcException(new Status(StatusCode.NotFound, ex.Message)); }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        { throw new RpcException(new Status(StatusCode.Cancelled, "Request cancelled")); }
    }
}
