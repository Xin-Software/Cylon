using System.ComponentModel.DataAnnotations;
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
            .WithDescription("Close a plan with caller attribution at the supplied expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<ClosePlanRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<ClosePlanRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A positive expected revision is required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new ClosePlanCommand(id, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version),
            context, commandBus);
    }

    private sealed record ClosePlanRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        int? ExpectedRevision);
}
