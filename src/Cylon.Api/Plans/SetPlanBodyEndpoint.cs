using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class SetPlanBodyEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/body", Handle)
            .WithName("SetPlanBody")
            .WithSummary("Set a plan body")
            .WithDescription("Replace the plan body at the supplied expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<SetPlanBodyRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<SetPlanBodyRequest>(context);
        if (request?.Body is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A body and positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new SetPlanBodyCommand(id, request.Body, revision,
                WorkItemEndpointSupport.CreateMutationContext(context), version), context, commandBus);
    }

    private sealed record SetPlanBodyRequest(string? Body, int? ExpectedRevision);
}
