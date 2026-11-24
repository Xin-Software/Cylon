using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkItems;

public sealed record GetRetrospectiveEligibilityQuery(Guid WorkItemId)
    : IQuery<RetrospectiveEligibilityResponse>;

public sealed record RetrospectiveEligibilityResponse(bool Selected, RetrospectiveSelectionReason[] Reasons);

public enum RetrospectiveSelectionReason
{
    AttemptCount,
    ExecutionDuration,
    Sample
}
