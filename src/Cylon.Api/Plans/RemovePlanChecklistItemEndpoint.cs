using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class RemovePlanChecklistItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapDelete("/{id}/checklist/{itemId}", Handle)
            .WithName("RemovePlanChecklistItem")
            .WithSummary("Remove a plan checklist item")
            .WithDescription("Remove one checklist item at the expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<RemovePlanChecklistItemRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, Guid itemId, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        if (itemId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "The checklist item ID must not be empty.");
        var request = await WorkItemEndpointSupport.ReadJsonAsync<RemovePlanChecklistItemRequest>(context);
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new RemovePlanChecklistItemCommand(id, itemId, revision,
                WorkItemEndpointSupport.CreateMutationContext(context), version), context, commandBus);
    }

    private sealed record RemovePlanChecklistItemRequest(int? ExpectedRevision);
}
