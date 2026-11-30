using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class MarkWorkItemReadyEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/ready", Handle)
            .WithName("MarkWorkItemReady")
            .WithSummary("Mark a work item ready")
            .WithDescription("Move a work item to ready with a JSON body containing required root caller attribution. Supply its current version in If-Match to prevent a stale update.")
            .Accepts<ReadyWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();
    }

    private static async Task<IResult> Handle(
        Guid id,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<ReadyWorkItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        if (auditedRequest.Body is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "An empty JSON object is required.");

        var command = new MarkWorkItemReadyCommand(
            id,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!),
            expectedVersion);
        var result = await commandBus.SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var changedId))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new WorkItemIdApiResponse(changedId.Id));
    }

    private sealed record ReadyWorkItemRequest(
        [property: Required] CallerAttributionRequest? Attribution);
}
