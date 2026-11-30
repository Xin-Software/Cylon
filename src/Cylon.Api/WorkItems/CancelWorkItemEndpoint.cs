using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class CancelWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/cancel", Handle)
            .WithName("CancelWorkItem")
            .WithSummary("Cancel a work item")
            .WithDescription("Cancel a work item with the supplied reason. Supply its current version in If-Match to prevent a stale update.")
            .Accepts<CancelWorkItemRequest>("application/json")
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

        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CancelWorkItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;

        var request = auditedRequest.Body;
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");

        var command = new CancelWorkItemCommand(
            id,
            request.Reason ?? string.Empty,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!),
            expectedVersion);
        var result = await commandBus.SendAsync<CancelWorkItemCommand, WorkItemIdResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var changedId))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new WorkItemIdApiResponse(changedId.Id));
    }

    private sealed record CancelWorkItemRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Reason);
}
