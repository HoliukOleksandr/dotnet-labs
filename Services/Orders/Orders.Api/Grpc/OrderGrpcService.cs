using Grpc.Core;
using Orders.Api.Protos;
using Orders.Bll.Services;

namespace Orders.Api.Grpc;

public sealed class OrderGrpcService(IOrderService orders) : OrderRpc.OrderRpcBase
{
    public override async Task<OrderMessage> GetOrder(OrderLookup request, ServerCallContext context)
    {
        try
        {
            var order = await orders.GetByIdAsync(request.Id, context.CancellationToken);
            var response = new OrderMessage { Id = order.Id, CustomerId = order.CustomerId, Status = order.Status,
                OrderDate = order.OrderDate.ToString("O"), TotalAmount = (double)order.TotalAmount };
            response.Items.AddRange(order.Items.Select(i => new OrderLine { ProductId = i.ProductId,
                ProductName = i.ProductName, Units = i.Units, UnitPrice = (double)i.UnitPrice }));
            return response;
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("NotFound", StringComparison.Ordinal))
        { throw new RpcException(new Status(StatusCode.NotFound, ex.Message)); }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        { throw new RpcException(new Status(StatusCode.Cancelled, "Request cancelled")); }
    }
}
