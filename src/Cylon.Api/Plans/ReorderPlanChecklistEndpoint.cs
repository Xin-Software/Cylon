using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class ReorderPlanChecklistEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/checklist/order", Handle)
            .WithName("ReorderPlanChecklist")
            .WithSummary("Reorder a plan checklist")
            .WithDescription("Set the checklist order from the supplied item ID array at the expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<ReorderPlanChecklistRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<ReorderPlanChecklistRequest>(context);
        if (request?.ItemIds is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "Checklist item IDs and a positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new ReorderPlanChecklistCommand(id, request.ItemIds, revision,
                WorkItemEndpointSupport.CreateMutationContext(context), version), context, commandBus);
    }

    private sealed record ReorderPlanChecklistRequest(Guid[]? ItemIds, int? ExpectedRevision);
}
