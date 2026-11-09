namespace Cylon.Api.WorkItems;

internal static class WorkItemEndpointRegistration
{
    public static RouteGroupBuilder MapWorkItemsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/work-items").WithTags("Work items");
        CreateWorkItemEndpoint.Map(group);
        GetWorkItemEndpoint.Map(group);
        ListWorkItemsEndpoint.Map(group);
        MarkWorkItemReadyEndpoint.Map(group);
        CancelWorkItemEndpoint.Map(group);
        SetWorkItemDependenciesEndpoint.Map(group);
        SetWorkItemVerificationCriteriaEndpoint.Map(group);
        DecomposeWorkItemEndpoint.Map(group);
        return group;
    }
}
