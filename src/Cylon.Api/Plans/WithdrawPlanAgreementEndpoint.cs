using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class WithdrawPlanAgreementEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/withdrawal", Handle)
            .WithName("WithdrawPlanAgreement")
            .WithSummary("Withdraw plan agreement")
            .WithDescription("Withdraw the configured actor's agreement at the supplied content revision. The configured actor must exist, and If-Match must contain the current aggregate version.")
            .Accepts<WithdrawPlanAgreementRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var request = await WorkItemEndpointSupport.ReadJsonAsync<WithdrawPlanAgreementRequest>(context);
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new WithdrawPlanAgreementCommand(id, revision,
                WorkItemEndpointSupport.CreateMutationContext(context), version), context, commandBus);
    }

    private sealed record WithdrawPlanAgreementRequest(int? ExpectedRevision);
}
