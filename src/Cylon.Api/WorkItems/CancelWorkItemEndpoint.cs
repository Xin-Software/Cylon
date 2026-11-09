using Cylon.Application.WorkItems;
using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class CancelWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/cancel", Handle)
            .WithName("CancelWorkItem")
            .Accepts<CancelWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();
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

        var request = await WorkItemEndpointSupport.ReadJsonAsync<CancelWorkItemRequest>(context);
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");

        var command = new CancelWorkItemCommand(
            new WorkItemId(id),
            request.Reason ?? string.Empty,
            WorkItemEndpointSupport.CreateMutationContext(context),
            expectedVersion);
        var result = await commandBus.SendAsync<CancelWorkItemCommand, WorkItemId>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var changedId))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new WorkItemIdApiResponse(changedId.Value));
    }

    private sealed record CancelWorkItemRequest(string? Reason);
}
