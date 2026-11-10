using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class SetPlanTitleEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/title", Handle)
            .WithName("SetPlanTitle")
            .WithSummary("Set a plan title")
            .WithDescription("Replace the plan title with caller attribution at the supplied expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<SetPlanTitleRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SetPlanTitleRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Title is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A title and positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new SetPlanTitleCommand(id, request.Title, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version), context, commandBus);
    }

    private sealed record SetPlanTitleRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Title,
        int? ExpectedRevision);
}
