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
        var reviewAttribution = ToAttribution(data.ReviewAttribution);
        var review = data.ReviewAttribution is null
            ? data.ExecutorId.HasValue && data.ReviewerId.HasValue && data.IsSelfReview.HasValue
                ? WorkReview.New(data.Id, data.WorkItemId, data.ExecutionId, data.ExecutorId.Value,
                    data.ReviewerId.Value, data.IsSelfReview.Value, data.ExecutionOutcome, data.Verdict,
                    data.CriterionResults, data.Cause, data.Recommendation, data.RecoveryDecision,
                    data.RecoveryReason, data.Version, data.ReviewedAt, data.RecoveryChildIds)
                : throw new InvalidOperationException("The stored legacy review is invalid.")
            : WorkReview.NewCaller(data.Id, data.WorkItemId, data.ExecutionId, data.ExecutorId,
                reviewAttribution!, data.ExecutionOutcome, data.Verdict, data.CriterionResults,
                data.Cause, data.Recommendation, data.RecoveryDecision, data.RecoveryReason,
                data.Version, data.ReviewedAt, data.RecoveryChildIds);
        return review.Value ?? throw new InvalidOperationException("The stored review is invalid.");
    }

    private static Cylon.Domain.CallerAttribution? ToAttribution(AttributionSnapshot? value) =>
        value is null ? null : value.Source switch
        {
            Cylon.Domain.AttributionSource.Caller => Cylon.Domain.CallerAttribution
                .CreateCaller((Cylon.Domain.AttributionKind)value.Kind, value.Label).ToValueOrThrow(),
            Cylon.Domain.AttributionSource.Legacy => Cylon.Domain.CallerAttribution
                .CreateLegacy((Cylon.Domain.AttributionKind)value.Kind, value.Label).ToValueOrThrow(),
            _ => throw new InvalidOperationException("The stored review attribution is invalid.")
        };

    private static WorkReviewReadModel ToContract(WorkReview review) =>
        new(review.Id.Value, review.WorkItemId.Value, review.ExecutionId.Value,
            review.LegacyExecutorId?.Value, review.LegacyReviewerId?.Value, review.IsSelfReview,
            review.ExecutionOutcome.ToContract(),
            review.Verdict.ToContract(), review.CriterionResults.Select(criterion =>
                new WorkReviewCriterionResultReadModel(criterion.CriterionId.Value, criterion.Description,
                    criterion.VerificationMethod.ToContract(), criterion.VerificationHint, criterion.Passed))
                .ToArray(),
            review.Cause, review.Recommendation, review.RecoveryDecision?.ToContract(),
            review.RecoveryReason, review.Version, review.ReviewedAt,
            review.RecoveryChildIds.Select(childId => childId.Value).ToArray(),
            (review.ReviewAttribution ?? Cylon.Domain.CallerAttribution.UnknownLegacy()).ToContract());

    private sealed record Snapshot(
        WorkReviewId Id,
        WorkItemId WorkItemId,
        WorkExecutionId ExecutionId,
        WorkActorId? ExecutorId,
        WorkActorId? ReviewerId,
        bool? IsSelfReview,
        AttributionSnapshot? ReviewAttribution,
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

    private sealed record AttributionSnapshot(
        Cylon.Domain.AttributionKind Kind,
        string? Label,
        Cylon.Domain.AttributionSource Source);
}
