using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkItems;

public sealed record SetWorkItemVerificationCriteriaCommand(
    WorkItemId WorkItemId, VerificationCriterion[] VerificationCriteria, MutationContext Context,
    int? ExpectedVersion = null) : ICommand<WorkItemId>;
