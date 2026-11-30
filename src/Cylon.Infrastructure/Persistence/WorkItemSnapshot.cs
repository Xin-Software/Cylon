using Cylon.Domain.WorkItems;

namespace Cylon.Infrastructure.Persistence;

internal static class WorkItemSnapshot
{
    public static Xin.Libs.Results.Result<WorkItem> Copy(WorkItem item) =>
        WorkItem.New(
            item.Id,
            item.ParentId,
            item.Title,
            item.Description,
            item.Version,
            item.Status,
            item.Kind,
            item.Dependencies.ToArray(),
            item.VerificationCriteria.Select(criterion => criterion with { }).ToArray(),
            item.CreatedAt,
            item.UpdatedAt,
            item.CurrentExecutionId,
            item.AttemptCount,
            item.PlanId,
            item.Difficulty
        );
}
