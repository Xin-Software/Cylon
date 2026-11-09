using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class ListWorkItemsHandler(IWorkItemReadStore workItemReadStore)
    : IQueryHandler<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>
{
    private const int MaximumPageSize = 100;

    public async Task<Result<PagedResponse<WorkItemReadModel>>> HandleAsync(
        ListWorkItemsQuery query,
        CancellationToken cancellationToken = default
    )
    {
        if (query.Page < 1)
            return Error.Validation("Page must be greater than zero.").ToFailureResult<PagedResponse<WorkItemReadModel>>();
        if (query.PageSize < 1 || query.PageSize > MaximumPageSize)
            return Error.Validation($"Page size must be between 1 and {MaximumPageSize}.")
                .ToFailureResult<PagedResponse<WorkItemReadModel>>();
        if (query.Status.HasValue && !Enum.IsDefined(query.Status.Value))
            return Error.Validation("Status is invalid.").ToFailureResult<PagedResponse<WorkItemReadModel>>();
        if (query.Kind.HasValue && !Enum.IsDefined(query.Kind.Value))
            return Error.Validation("Kind is invalid.").ToFailureResult<PagedResponse<WorkItemReadModel>>();
        if (query.ParentId == Guid.Empty)
            return Error.Validation("Parent ID must not be empty.").ToFailureResult<PagedResponse<WorkItemReadModel>>();

        var offset = ((long)query.Page - 1) * query.PageSize;
        if (offset > int.MaxValue)
            return Error.Validation("The requested page offset is too large.")
                .ToFailureResult<PagedResponse<WorkItemReadModel>>();

        var readResult = await workItemReadStore.ReadPageAsync(
            (int)offset,
            query.PageSize,
            query.Status?.ToDomain(),
            query.Kind?.ToDomain(),
            query.ParentId.HasValue ? new WorkItemId(query.ParentId.Value) : null,
            cancellationToken
        ).ConfigureAwait(false);
        if (!readResult.IsSuccessGetValue(out var readPage))
            return readResult.Error.ToFailureResult<PagedResponse<WorkItemReadModel>>();

        return new PagedResponse<WorkItemReadModel>
        {
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = readPage.TotalCount,
            TotalPages = (int)(((long)readPage.TotalCount + query.PageSize - 1) / query.PageSize),
            Items = readPage.Items
        }.ToResult();
    }
}
