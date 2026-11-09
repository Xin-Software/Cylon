namespace Cylon.Api.Plans;

internal static class PlanEndpointRegistration
{
    public static RouteGroupBuilder MapPlansEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/plans").WithTags("Plans");
        CreatePlanEndpoint.Map(group);
        GetPlanEndpoint.Map(group);
        ListPlansEndpoint.Map(group);
        SetPlanTitleEndpoint.Map(group);
        SetPlanBodyEndpoint.Map(group);
        AddPlanChecklistItemEndpoint.Map(group);
        EditPlanChecklistItemEndpoint.Map(group);
        RemovePlanChecklistItemEndpoint.Map(group);
        ReorderPlanChecklistEndpoint.Map(group);
        SetPlanChecklistItemCheckedEndpoint.Map(group);
        AgreePlanEndpoint.Map(group);
        WithdrawPlanAgreementEndpoint.Map(group);
        ClosePlanEndpoint.Map(group);
        AbandonPlanEndpoint.Map(group);
        return group;
    }
}
