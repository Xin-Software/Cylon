using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class UnblockWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/unblock", Handle)
            .WithName("UnblockWorkItem")
            .WithSummary("Unblock a work item")
            .WithDescription("Return a blocked work item to ready. Supply its current version in If-Match.")
            .Accepts<UnblockWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<UnblockWorkItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        if (auditedRequest.Body is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "An empty JSON object is required.");
        var command = new UnblockWorkItemCommand(
            id, WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), expectedVersion);
        var result = await commandBus.SendAsync<UnblockWorkItemCommand, WorkItemIdResponse>(command, context.RequestAborted);
        return result.IsSuccessGetValue(out var changed)
            ? TypedResults.Ok(new WorkItemIdApiResponse(changed.Id))
            : ApiProblems.FromError(context, result.Error);
    }

    private sealed record UnblockWorkItemRequest(
        [property: Required] CallerAttributionRequest? Attribution);
}
