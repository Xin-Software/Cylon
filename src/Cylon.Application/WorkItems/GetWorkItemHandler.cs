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
        var result = await workItemStore.LoadAsync(query.WorkItemId, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccessGetValue(out var item))
            return result.Error.ToFailureResult<WorkItemReadModel>();

        return ToReadModel(item).ToResult();
    }

    internal static WorkItemReadModel ToReadModel(WorkItem item) =>
        new(
            item.Id.Value,
            item.ParentId?.Value,
            item.Title,
            item.Description,
            item.Version,
            item.Status,
            item.Kind,
            item.Dependencies.Select(dependency => dependency.Value).ToArray(),
            item.VerificationCriteria
                .Select(criterion => new VerificationCriterionReadModel(
                    criterion.Id.Value,
                    criterion.Description,
                    criterion.VerificationMethod,
                    criterion.VerificationHint
                ))
                .ToArray(),
            item.CreatedAt,
            item.UpdatedAt,
            item.CurrentExecutionId?.Value,
            item.AttemptCount
        );
}
