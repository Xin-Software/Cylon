using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class BlockWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/block", Handle)
            .WithName("BlockWorkItem")
            .WithSummary("Block a work item")
            .WithDescription("Block a work item with the supplied reason. Supply its current version in If-Match.")
            .Accepts<BlockWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");

        var request = await WorkItemEndpointSupport.ReadJsonAsync<BlockWorkItemRequest>(context);
        if (request is null || string.IsNullOrWhiteSpace(request.Reason))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A nonblank block reason is required.");
        var command = new BlockWorkItemCommand(
            id, request.Reason, WorkItemEndpointSupport.CreateMutationContext(context), expectedVersion);
        var result = await commandBus.SendAsync<BlockWorkItemCommand, WorkItemIdResponse>(command, context.RequestAborted);
        return result.IsSuccessGetValue(out var changed)
            ? TypedResults.Ok(new WorkItemIdApiResponse(changed.Id))
            : ApiProblems.FromError(context, result.Error);
    }

    private sealed record BlockWorkItemRequest(string? Reason);
}
