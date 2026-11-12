using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;

namespace Cylon.Api.Plans;

internal static class EditPlanChecklistItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/checklist/{itemId}", Handle)
            .WithName("EditPlanChecklistItem")
            .WithSummary("Edit a plan checklist item")
            .WithDescription("Replace one checklist item's text with caller attribution at the expected content revision. Send the current aggregate version in If-Match.")
            .Accepts<EditPlanChecklistItemRequest>("application/json")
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
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<EditPlanChecklistItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Text is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "Checklist text and positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new EditPlanChecklistItemCommand(id, itemId, request.Text, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version), context, commandBus);
    }

    private sealed record EditPlanChecklistItemRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Text,
        int? ExpectedRevision);
}
