using Cylon.Domain.WorkItems;
using WorkItemReadModel = Cylon.Application.Contracts.WorkItems.WorkItemReadModel;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public interface IWorkItemReadStore
{
    Task<Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>> ReadPageAsync(
        int offset,
        int pageSize,
        WorkItemStatus? status,
        WorkItemKind? kind,
        WorkItemId? parentId,
        CancellationToken cancellationToken = default
    );
}
