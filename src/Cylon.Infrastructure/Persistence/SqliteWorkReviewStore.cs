using System.Text.Json;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Microsoft.Data.Sqlite;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkReviewStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkReview, WorkReviewId>(transaction, "work_reviews")
{
    protected override Guid Id(WorkReview item) => item.Id.Value;
    protected override Guid Id(WorkReviewId id) => id.Value;
    protected override int Version(WorkReview item) => item.Version;
    protected override string ExtraColumns => ", work_item_id, execution_id, executor_id, reviewer_id";
    protected override string ExtraValues => ", $item, $execution, $executor, $reviewer";

    protected override void AddParameters(SqliteCommand command, WorkReview item)
    {
        command.Parameters.AddWithValue("$item", item.WorkItemId.Value.ToString());
        command.Parameters.AddWithValue("$execution", item.ExecutionId.Value.ToString());
        command.Parameters.AddWithValue("$executor", item.ExecutorId.Value.ToString());
        command.Parameters.AddWithValue("$reviewer", item.ReviewerId.Value.ToString());
    }

    protected override Result<Unit> ValidateAdd(WorkReview item)
    {
        using var duplicate = Transaction.Command("SELECT COUNT(*) FROM work_reviews WHERE execution_id = $execution");
        duplicate.Parameters.AddWithValue("$execution", item.ExecutionId.Value.ToString());
        if (Convert.ToInt32(duplicate.ExecuteScalar()) != 0)
            return Error.Validation("An execution already has a review.").ToFailureResult<Unit>();
        using var execution = Transaction.Command("SELECT payload FROM work_executions WHERE id = $execution");
        execution.Parameters.AddWithValue("$execution", item.ExecutionId.Value.ToString());
        if (execution.ExecuteScalar() is not string payload)
            return Error.Validation("The reviewed execution does not exist.").ToFailureResult<Unit>();
        var snapshot = JsonSerializer.Deserialize<ExecutionSnapshot>(payload);
        if (snapshot is null || !snapshot.IsCompleted || snapshot.WorkItemId != item.WorkItemId
            || snapshot.ExecutorId != item.ExecutorId || snapshot.Outcome != item.ExecutionOutcome
            || !snapshot.CompletedAt.HasValue || snapshot.CompletedAt > item.ReviewedAt)
            return Error.Validation("The review must match its completed execution.").ToFailureResult<Unit>();
        foreach (var childId in item.RecoveryChildIds)
        {
            using var child = Transaction.Command("""
                SELECT child.payload FROM work_items child
                JOIN work_item_dependencies dependency ON dependency.dependency_id = child.id
                WHERE child.id = $child AND dependency.work_item_id = $parent
                """);
            child.Parameters.AddWithValue("$child", childId.Value.ToString());
            child.Parameters.AddWithValue("$parent", item.WorkItemId.Value.ToString());
            var childSnapshot = child.ExecuteScalar() is string childPayload
                ? JsonSerializer.Deserialize<ChildSnapshot>(childPayload) : null;
            if (childSnapshot is null || childSnapshot.Id != childId || childSnapshot.ParentId != item.WorkItemId)
                return Error.Validation("Recovery children must exist under the reviewed item and remain its prerequisites.")
                    .ToFailureResult<Unit>();
        }
        return Result<Unit>.Success();
    }

    protected override Result<Unit> ValidateChange(WorkReview item, WorkReview original) =>
        Error.Validation("Reviews are immutable.").ToFailureResult<Unit>();

    protected override WorkReview Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(payload)
            ?? throw new InvalidOperationException("The stored review is invalid.");
        return WorkReview.New(data.Id, data.WorkItemId, data.ExecutionId, data.ExecutorId,
            data.ReviewerId, data.IsSelfReview, data.ExecutionOutcome, data.Verdict, data.CriterionResults,
            data.Cause, data.Recommendation, data.RecoveryDecision, data.RecoveryReason, data.Version,
            data.ReviewedAt, data.RecoveryChildIds).Value ?? throw new InvalidOperationException("The stored review is invalid.");
    }

    private sealed record Snapshot(WorkReviewId Id, WorkItemId WorkItemId, WorkExecutionId ExecutionId,
        WorkActorId ExecutorId, WorkActorId ReviewerId, bool IsSelfReview, WorkExecutionOutcome ExecutionOutcome,
        WorkReviewVerdict Verdict, WorkReviewCriterionResult[] CriterionResults, string? Cause,
        string? Recommendation, WorkRecoveryDecision? RecoveryDecision, string? RecoveryReason,
        int Version, DateTimeOffset ReviewedAt, WorkItemId[]? RecoveryChildIds = null);
    private sealed record ExecutionSnapshot(WorkItemId WorkItemId, WorkActorId ExecutorId,
        bool IsCompleted, WorkExecutionOutcome? Outcome, DateTimeOffset? CompletedAt);
    private sealed record ChildSnapshot(WorkItemId Id, WorkItemId? ParentId);
}
