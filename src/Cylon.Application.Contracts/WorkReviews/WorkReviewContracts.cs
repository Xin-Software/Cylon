using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkReviews;

public sealed record WorkReviewIdResponse(Guid Id);

public sealed record RecordSuccessfulWorkReviewCommand(
    Guid WorkItemId,
    Guid ExecutionId,
    WorkReviewCriterionInput[] CriterionResults,
    MutationContext Context) : ICommand<WorkReviewIdResponse>;

public sealed record RecordFailedWorkReviewCommand(
    Guid WorkItemId,
    Guid ExecutionId,
    WorkRecoveryDecision RecoveryDecision,
    string Cause,
    string Recommendation,
    string? RecoveryReason,
    MutationContext Context) : ICommand<WorkReviewIdResponse>;

public sealed record RecordFailedWorkReviewAndDecomposeCommand(
    Guid WorkItemId,
    Guid ExecutionId,
    string Cause,
    string Recommendation,
    string RecoveryReason,
    bool ResolutionIsClear,
    WorkItemChildSpecification[] Children,
    MutationContext Context) : ICommand<WorkReviewIdResponse>;

public sealed record WorkReviewCriterionInput(Guid CriterionId, bool Passed);

public enum WorkReviewVerdict
{
    Approved = 10,
    Rejected = 20,
    Failed = 30
}

public enum WorkRecoveryDecision
{
    Retry = 10,
    Decompose = 20,
    Unresolved = 30,
    Cancel = 40
}
