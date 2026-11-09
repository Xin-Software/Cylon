using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkReviews;

public sealed record RecordFailedWorkReviewCommand(
    WorkItemId WorkItemId,
    WorkExecutionId ExecutionId,
    WorkRecoveryDecision RecoveryDecision,
    string Cause,
    string Recommendation,
    string? RecoveryReason,
    MutationContext Context) : ICommand<WorkReviewId>;
