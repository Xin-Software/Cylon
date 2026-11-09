using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class AddPlanChecklistItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/checklist", Handle)
            .WithName("AddPlanChecklistItem")
            .Accepts<AddPlanChecklistItemRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<AddPlanChecklistItemRequest>(context);
        if (request?.Text is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "Checklist text and positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new AddPlanChecklistItemCommand(id, GuidFactory.New(), request.Text, revision,
                WorkItemEndpointSupport.CreateMutationContext(context), version), context, commandBus);
    }

    private sealed record AddPlanChecklistItemRequest(string? Text, int? ExpectedRevision);
}
