using Cylon.Application.Contracts.WorkExecutions;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public interface IWorkExecutionReadStore
{
    Task<Result<WorkExecutionReadModel[]>> ReadForWorkItemAsync(
        Guid workItemId,
        CancellationToken cancellationToken = default);
}
