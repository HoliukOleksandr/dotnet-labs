using Grpc.Core;
using MediatR;
using Reviews.Application.Reviews.Queries.GetReviewsList;
using Reviews.WebApi.Protos;

namespace Reviews.WebApi.Grpc;

public sealed class ReviewGrpcService(ISender sender) : ReviewRpc.ReviewRpcBase
{
    public override async Task<ReviewsMessage> GetProductReviews(ReviewsLookup request, ServerCallContext context)
    {
        try
        {
            var page = await sender.Send(new GetReviewsListQuery(request.ProductId, Page: 1,
                PageSize: Math.Clamp(request.PageSize, 1, 100)), context.CancellationToken);
            var response = new ReviewsMessage { TotalCount = (int)Math.Min(int.MaxValue, page.TotalCount) };
            response.Items.AddRange(page.Items.Select(r => new ReviewMessage { Id = r.Id, ProductId = r.ProductId,
                ProductName = r.ProductName, AuthorName = r.AuthorName, Rating = r.Rating, Text = r.Text,
                CommentsCount = r.CommentsCount }));
            return response;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        { throw new RpcException(new Status(StatusCode.Cancelled, "Request cancelled")); }
        catch (Exception)
        { throw new RpcException(new Status(StatusCode.Internal, "Unable to retrieve reviews")); }
    }
}
