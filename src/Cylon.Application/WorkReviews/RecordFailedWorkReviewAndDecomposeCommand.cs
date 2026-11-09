using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkReviews;

public sealed record RecordFailedWorkReviewAndDecomposeCommand(
    WorkItemId WorkItemId,
    WorkExecutionId ExecutionId,
    string Cause,
    string Recommendation,
    string RecoveryReason,
    bool ResolutionIsClear,
    WorkItemChildSpecification[] Children,
    MutationContext Context) : ICommand<WorkReviewId>;
