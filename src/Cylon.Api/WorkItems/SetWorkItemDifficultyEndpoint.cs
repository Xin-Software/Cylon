using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class SetWorkItemDifficultyEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPut("/{id}/difficulty", Handle)
            .WithName("SetWorkItemDifficulty")
            .WithSummary("Set work item difficulty")
            .WithDescription("Set the difficulty of an unrated work item that is neither Done nor Cancelled. Supply its current version in If-Match to prevent a stale update.")
            .Accepts<SetDifficultyRequest>("application/json")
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

        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SetDifficultyRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;

        var request = auditedRequest.Body;
        if (request?.Difficulty is not { } difficulty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A difficulty rating is required.");

        var command = new SetWorkItemDifficultyCommand(
            id,
            difficulty,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!),
            expectedVersion);
        var result = await commandBus.SendAsync<SetWorkItemDifficultyCommand, WorkItemIdResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var changedId))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new WorkItemIdApiResponse(changedId.Id));
    }

    private sealed record SetDifficultyRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] WorkItemDifficulty? Difficulty);
}
