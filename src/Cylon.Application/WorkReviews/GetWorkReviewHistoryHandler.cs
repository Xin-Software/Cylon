using Cylon.Application.Contracts.WorkReviews;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkReviews;

public sealed class GetWorkReviewHistoryHandler(
    IStore<WorkItem, WorkItemId> items,
    IWorkReviewReadStore reviews)
    : IQueryHandler<GetWorkReviewHistoryQuery, WorkReviewReadModel[]>
{
    public async Task<Result<WorkReviewReadModel[]>> HandleAsync(
        GetWorkReviewHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        var item = await items.LoadAsync(new WorkItemId(query.WorkItemId), cancellationToken);
        if (!item.IsSuccessGetValue(out _))
            return item.Error.ToFailureResult<WorkReviewReadModel[]>();
        return await reviews.ReadForWorkItemAsync(query.WorkItemId, cancellationToken);
    }
}
