using Cylon.Api.WorkItemRetrospectives;
using Cylon.Api.WorkExecutions;
using Cylon.Api.WorkReviews;

namespace Cylon.Api.WorkItems;

internal static class WorkItemEndpointRegistration
{
    public static RouteGroupBuilder MapWorkItemsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/work-items").WithTags("Work items");
        CreateWorkItemEndpoint.Map(group);
        WorkItemChangesEndpoint.Map(group);
        GetWorkItemEndpoint.Map(group);
        GetWorkItemHandoffEndpoint.Map(group);
        GetRetrospectiveEligibilityEndpoint.Map(group);
        ListWorkItemsEndpoint.Map(group);
        MarkWorkItemReadyEndpoint.Map(group);
        BlockWorkItemRoutingEndpoint.Map(group);
        UnblockWorkItemEndpoint.Map(group);
        CancelWorkItemEndpoint.Map(group);
        WorkExecutionEndpointRegistration.Map(group);
        WorkReviewEndpointRegistration.Map(group);
        WorkItemRetrospectiveEndpoints.Map(group);
        SetWorkItemDependenciesEndpoint.Map(group);
        SetWorkItemDifficultyEndpoint.Map(group);
        SetWorkItemVerificationCriteriaEndpoint.Map(group);
        DecomposeWorkItemEndpoint.Map(group);
        return group;
    }
}
