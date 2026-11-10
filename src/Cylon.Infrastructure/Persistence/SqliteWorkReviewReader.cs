using System.Text.Json;
using Cylon.Application;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Application.WorkReviews;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;
using DomainExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainReviewVerdict = Cylon.Domain.WorkReviews.WorkReviewVerdict;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkReviewReader(SqlitePersistenceContext context) : IWorkReviewReadStore
{
    public async Task<Result<WorkReviewReadModel[]>> ReadForWorkItemAsync(
        Guid workItemId,
        CancellationToken cancellationToken = default)
    {
        var payloads = await context.WorkReviews.AsNoTracking()
            .Where(review => review.WorkItemId == workItemId.ToString())
            .Select(review => review.Payload)
            .ToArrayAsync(cancellationToken);
        var reviews = payloads.Select(Deserialize)
            .OrderByDescending(review => review.ReviewedAt)
            .Select(ToContract)
            .ToArray();
        return reviews.ToResult();
    }

    private static WorkReview Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(payload)
            ?? throw new InvalidOperationException("The stored review is invalid.");
        return WorkReview.New(data.Id, data.WorkItemId, data.ExecutionId, data.ExecutorId,
            data.ReviewerId, data.IsSelfReview, data.ExecutionOutcome, data.Verdict,
            data.CriterionResults, data.Cause, data.Recommendation, data.RecoveryDecision,
            data.RecoveryReason, data.Version, data.ReviewedAt, data.RecoveryChildIds).Value
            ?? throw new InvalidOperationException("The stored review is invalid.");
    }

    private static WorkReviewReadModel ToContract(WorkReview review) =>
        new(review.Id.Value, review.WorkItemId.Value, review.ExecutionId.Value, review.ExecutorId.Value,
            review.ReviewerId.Value, review.IsSelfReview
                ?? throw new InvalidOperationException("Caller review history requires the caller-aware review reader."),
            review.ExecutionOutcome.ToContract(),
            review.Verdict.ToContract(), review.CriterionResults.Select(criterion =>
                new WorkReviewCriterionResultReadModel(criterion.CriterionId.Value, criterion.Description,
                    criterion.VerificationMethod.ToContract(), criterion.VerificationHint, criterion.Passed))
                .ToArray(),
            review.Cause, review.Recommendation, review.RecoveryDecision?.ToContract(),
            review.RecoveryReason, review.Version, review.ReviewedAt,
            review.RecoveryChildIds.Select(childId => childId.Value).ToArray());

    private sealed record Snapshot(
        WorkReviewId Id,
        WorkItemId WorkItemId,
        WorkExecutionId ExecutionId,
        WorkActorId ExecutorId,
        WorkActorId ReviewerId,
        bool IsSelfReview,
        DomainExecutionOutcome ExecutionOutcome,
        DomainReviewVerdict Verdict,
        WorkReviewCriterionResult[] CriterionResults,
        string? Cause,
        string? Recommendation,
        DomainRecoveryDecision? RecoveryDecision,
        string? RecoveryReason,
        int Version,
        DateTimeOffset ReviewedAt,
        WorkItemId[]? RecoveryChildIds = null);
}
