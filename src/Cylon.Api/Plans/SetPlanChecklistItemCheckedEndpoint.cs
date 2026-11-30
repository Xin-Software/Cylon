using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class SetPlanChecklistItemCheckedEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/checklist/{itemId}/checked", Handle)
            .WithName("SetPlanChecklistItemChecked")
            .WithSummary("Set a plan checklist item state")
            .WithDescription("Set one checklist item's checked state with caller attribution at the expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<SetPlanChecklistItemCheckedRequest>("application/json")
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
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SetPlanChecklistItemCheckedRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.IsChecked is null
            || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "The checked state and a positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new SetPlanChecklistItemCheckedCommand(id, itemId, request.IsChecked.Value, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version), context, commandBus);
    }

    private sealed record SetPlanChecklistItemCheckedRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        bool? IsChecked,
        int? ExpectedRevision);
}
