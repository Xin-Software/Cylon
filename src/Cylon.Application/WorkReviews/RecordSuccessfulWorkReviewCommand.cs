using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkReviews;

public sealed record RecordSuccessfulWorkReviewCommand(
    WorkItemId WorkItemId,
    WorkExecutionId ExecutionId,
    WorkReviewCriterionInput[] CriterionResults,
    MutationContext Context) : ICommand<WorkReviewId>;
