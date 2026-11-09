using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class GetWorkItemHandler(IStore<WorkItem, WorkItemId> workItemStore)
    : IQueryHandler<GetWorkItemQuery, WorkItemReadModel>
{
    public async Task<Result<WorkItemReadModel>> HandleAsync(
        GetWorkItemQuery query,
        CancellationToken cancellationToken = default
    )
    {
        var result = await workItemStore.LoadAsync(new WorkItemId(query.WorkItemId), cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccessGetValue(out var item))
            return result.Error.ToFailureResult<WorkItemReadModel>();

        return item.ToContract().ToResult();
    }
}
