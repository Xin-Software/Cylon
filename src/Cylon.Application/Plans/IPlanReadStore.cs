using Cylon.Application.Contracts.Plans;
using Xin.Libs.Results;

namespace Cylon.Application.Plans;

public interface IPlanReadStore
{
    Task<Result<(int TotalCount, IReadOnlyList<PlanReadModel> Items)>> ReadPageAsync(
        int offset,
        int pageSize,
        PlanStatus? status,
        CancellationToken cancellationToken = default);
}
