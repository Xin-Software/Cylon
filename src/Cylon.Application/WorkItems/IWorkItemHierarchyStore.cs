using Cylon.Domain.WorkItems;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public interface IWorkItemHierarchyStore
{
    Task<Result<WorkItemHierarchySnapshot>> LoadAsync(CancellationToken cancellationToken = default);
    Result<Unit> AddRange(WorkItem[] items);
}
