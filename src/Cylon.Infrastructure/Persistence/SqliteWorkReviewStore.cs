using System.Text.Json;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkReviewStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkReview, WorkReviewId>(transaction)
{
    protected override Guid Id(WorkReview item) => item.Id.Value;
    protected override Guid Id(WorkReviewId id) => id.Value;
    protected override int Version(WorkReview item) => item.Version;
    protected override Result<Unit> ValidateAdd(WorkReview item)
    {
        if (Context.WorkReviews.AsNoTracking().Any(review =>
                review.ExecutionId == item.ExecutionId.Value.ToString()))
            return Error.Validation("An execution already has a review.").ToFailureResult<Unit>();
        var payload = Context.WorkExecutions.AsNoTracking()
            .Where(execution => execution.Id == item.ExecutionId.Value.ToString())
            .Select(execution => execution.Payload).SingleOrDefault();
        if (payload is null)
            return Error.Validation("The reviewed execution does not exist.").ToFailureResult<Unit>();
        var snapshot = JsonSerializer.Deserialize<ExecutionSnapshot>(payload);
        if (snapshot is null || !snapshot.IsCompleted || snapshot.WorkItemId != item.WorkItemId
            || snapshot.ExecutorId != item.ExecutorId || snapshot.Outcome != item.ExecutionOutcome
            || !snapshot.CompletedAt.HasValue || snapshot.CompletedAt > item.ReviewedAt)
            return Error.Validation("The review must match its completed execution.").ToFailureResult<Unit>();
        var recoveryIds = item.RecoveryChildIds.Select(childId => childId.Value.ToString()).ToArray();
        var recoveryChildren = (from child in Context.WorkItems.AsNoTracking()
            join dependency in Context.WorkItemDependencies.AsNoTracking()
                on child.Id equals dependency.DependencyId
            where recoveryIds.Contains(child.Id) && dependency.WorkItemId == item.WorkItemId.Value.ToString()
            select child.Payload).ToArray();
        var childSnapshots = recoveryChildren.Select(childPayload =>
            JsonSerializer.Deserialize<ChildSnapshot>(childPayload)).ToArray();
        foreach (var childId in item.RecoveryChildIds)
        {
            var childSnapshot = childSnapshots.FirstOrDefault(snapshot => snapshot?.Id == childId);
            if (childSnapshot is null || childSnapshot.ParentId != item.WorkItemId)
                return Error.Validation("Recovery children must exist under the reviewed item and remain its prerequisites.")
                    .ToFailureResult<Unit>();
        }
        return Result<Unit>.Success();
    }

    protected override Result<Unit> ValidateChange(WorkReview item, WorkReview original) =>
        Error.Validation("Reviews are immutable.").ToFailureResult<Unit>();

    protected override StoredSnapshot? Current(Guid id) =>
        Context.WorkReviews.AsNoTracking().Where(review => review.Id == id.ToString())
            .Select(review => (StoredSnapshot?)new StoredSnapshot(review.Version, review.Payload)).SingleOrDefault();
    protected override void Insert(WorkReview item, string payload)
    {
        Context.WorkReviews.Add(new()
        {
            Id = Id(item).ToString(),
            Version = Version(item),
            WorkItemId = item.WorkItemId.Value.ToString(),
            ExecutionId = item.ExecutionId.Value.ToString(),
            ExecutorId = item.ExecutorId.Value.ToString(),
            ReviewerId = item.ReviewerId.Value.ToString(),
            Payload = payload
        });
        Context.SaveChanges();
    }
    protected override bool Update(WorkReview item, string payload, int expectedVersion, string expectedPayload) => false;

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
