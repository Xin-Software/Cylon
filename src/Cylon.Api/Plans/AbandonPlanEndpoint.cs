using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class AbandonPlanEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/abandon", Handle)
            .WithName("AbandonPlan")
            .WithSummary("Abandon a plan")
            .WithDescription("Abandon a plan at the supplied expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<AbandonPlanRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<AbandonPlanRequest>(context);
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new AbandonPlanCommand(id, revision, WorkItemEndpointSupport.CreateMutationContext(context), version),
            context, commandBus);
    }

    private sealed record AbandonPlanRequest(int? ExpectedRevision);
}
