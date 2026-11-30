using System.ComponentModel.DataAnnotations;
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
            .WithDescription("Withdraw agreement with caller attribution at the supplied content revision. Send the current aggregate version in If-Match.")
            .Accepts<WithdrawPlanAgreementRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<WithdrawPlanAgreementRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new WithdrawPlanAgreementCommand(id, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version), context, commandBus);
    }

    private sealed record WithdrawPlanAgreementRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        int? ExpectedRevision);
}
