using Cylon.Application.Contracts.WorkReviews;
using Xin.Libs.Results;

namespace Cylon.Application.WorkReviews;

public interface IWorkReviewReadStore
{
    Task<Result<WorkReviewReadModel[]>> ReadForWorkItemAsync(
        Guid workItemId,
        CancellationToken cancellationToken = default);
}
