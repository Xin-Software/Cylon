using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;

namespace Cylon.Application.WorkItems;

public sealed record ListWorkItemsQuery(
    int Page = 1,
    int PageSize = 25,
    WorkItemStatus? Status = null,
    WorkItemKind? Kind = null,
    WorkItemId? ParentId = null
) : IQuery<PagedResponse<WorkItemReadModel>>;
