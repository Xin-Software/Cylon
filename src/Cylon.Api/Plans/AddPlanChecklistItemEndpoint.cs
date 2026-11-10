using System.ComponentModel.DataAnnotations;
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
            .WithSummary("Add a plan checklist item")
            .WithDescription("Append a checklist item with caller attribution and supplied text at the expected content revision. The server creates the item ID; send the current aggregate version in If-Match.")
            .Accepts<AddPlanChecklistItemRequest>("application/json")
            .DescribePlanMutation();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        var problem = PlanEndpointSupport.ValidateMutation(context, id, out var version);
        if (problem is not null)
            return problem;
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<AddPlanChecklistItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Text is null || !PlanEndpointSupport.TryExpectedRevision(request.ExpectedRevision, out var revision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "Checklist text and positive expected revision are required.");
        return await PlanEndpointSupport.SendMutationAsync(
            new AddPlanChecklistItemCommand(id, GuidFactory.New(), request.Text, revision,
                WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), version), context, commandBus);
    }

    private sealed record AddPlanChecklistItemRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Text,
        int? ExpectedRevision);
}
