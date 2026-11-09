using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class ClosePlanEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/close", Handle)
            .WithName("ClosePlan")
            .WithSummary("Close a plan")
            .WithDescription("Close a plan at the supplied expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<ClosePlanRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<ClosePlanRequest>(context);
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new ClosePlanCommand(id, revision, WorkItemEndpointSupport.CreateMutationContext(context), version),
            context, commandBus);
    }

    private sealed record ClosePlanRequest(int? ExpectedRevision);
}
