using Cylon.Application.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Api.WorkItems;

internal static class CreateWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/", Handle)
            .WithName("CreateWorkItem")
            .Accepts<CreateWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>(StatusCodes.Status201Created)
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .WithOpenApi(operation =>
            {
                operation.Responses["201"].Headers["Location"] = new Microsoft.OpenApi.Models.OpenApiHeader
                {
                    Description = "Relative URI of the created work item.",
                    Schema = new Microsoft.OpenApi.Models.OpenApiSchema { Type = "string", Format = "uri-reference" }
                };
                return operation;
            });
    }

    private static async Task<IResult> Handle(
        HttpContext context,
        ICommandBus commandBus)
    {
        var request = await WorkItemEndpointSupport.ReadJsonAsync<CreateWorkItemRequest>(context);
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");

        var command = new CreateWorkItemCommand(
            request.Title ?? string.Empty,
            request.Description ?? string.Empty,
            request.Kind,
            WorkItemEndpointSupport.CreateMutationContext(context));
        var result = await commandBus.SendAsync<CreateWorkItemCommand, WorkItemId>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var id))
            return ApiProblems.FromError(context, result.Error);

        var response = new WorkItemIdApiResponse(id.Value);
        return TypedResults.Created($"/api/work-items/{id.Value}", response);
    }

    private sealed record CreateWorkItemRequest(
        string? Title,
        string? Description,
        WorkItemKind Kind);
}
