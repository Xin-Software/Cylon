using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public sealed class GetWorkExecutionHistoryHandler(
    IStore<WorkItem, WorkItemId> items,
    IWorkExecutionReadStore executions)
    : IQueryHandler<GetWorkExecutionHistoryQuery, WorkExecutionReadModel[]>
{
    public async Task<Result<WorkExecutionReadModel[]>> HandleAsync(
        GetWorkExecutionHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        var item = await items.LoadAsync(new WorkItemId(query.WorkItemId), cancellationToken);
        if (!item.IsSuccessGetValue(out _))
            return item.Error.ToFailureResult<WorkExecutionReadModel[]>();
        return await executions.ReadForWorkItemAsync(query.WorkItemId, cancellationToken);
    }
}
