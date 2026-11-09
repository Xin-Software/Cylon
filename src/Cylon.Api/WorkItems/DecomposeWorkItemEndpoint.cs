using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class DecomposeWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/decomposition", Handle)
            .WithName("DecomposeWorkItem")
            .WithSummary("Decompose a work item")
            .WithDescription("Create child work items from complete child specifications. Use temporary reference IDs for links between children, and supply the parent's current version in If-Match.")
            .Accepts<DecomposeWorkItemRequest>("application/json")
            .Produces<WorkItemIdsApiResponse>()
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

        var request = await WorkItemEndpointSupport.ReadJsonAsync<DecomposeWorkItemRequest>(context);
        if (request?.Children is null || request.Children.Length == 0 || request.Children.Any(child =>
                child is null
                || child.ReferenceId == Guid.Empty
                || child.Dependencies is null
                || child.VerificationCriteria is null
                || child.VerificationCriteria.Any(criterion => criterion is null)))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "Complete child specifications are required.");

        var children = request.Children.Select(child => new WorkItemChildSpecification(
            child.ReferenceId,
            child.ParentId,
            child.Title ?? string.Empty,
            child.Description ?? string.Empty,
            child.Kind,
            child.Dependencies!,
            WorkItemEndpointSupport.MapCriteria(child.VerificationCriteria!))).ToArray();
        var command = new DecomposeWorkItemCommand(
            id,
            children,
            WorkItemEndpointSupport.CreateMutationContext(context),
            expectedVersion);
        var result = await commandBus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var ids))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new WorkItemIdsApiResponse(ids.Ids));
    }

    private sealed record DecomposeWorkItemRequest(ChildRequest[]? Children);

    private sealed record ChildRequest(
        Guid ReferenceId,
        Guid ParentId,
        string? Title,
        string? Description,
        WorkItemKind Kind,
        Guid[]? Dependencies,
        VerificationCriterionRequest?[]? VerificationCriteria);
}
