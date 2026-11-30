using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class CreateWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/", Handle)
            .WithName("CreateWorkItem")
            .WithSummary("Create a work item")
            .WithDescription("Create a backlog work item with root caller attribution. Agent callers must supply difficulty. Human callers may omit difficulty. A supplied planId must be a nonempty GUID. The API does not check plan existence or status. The response includes the new ID and a Location header.")
            .Accepts<CreateWorkItemRequest>("application/json")
            .Produces<WorkItemIdApiResponse>(StatusCodes.Status201Created)
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerAttribution()
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Responses ??= [];
                var response = operation.Responses.GetValueOrDefault("201") as Microsoft.OpenApi.OpenApiResponse
                    ?? new Microsoft.OpenApi.OpenApiResponse { Description = "Created" };
                response.Headers ??= new Dictionary<string, Microsoft.OpenApi.IOpenApiHeader>();
                operation.Responses["201"] = response;
                response.Headers.Add("Location", new Microsoft.OpenApi.OpenApiHeader
                {
                    Description = "Relative URI of the created work item.",
                    Schema = new Microsoft.OpenApi.OpenApiSchema { Type = Microsoft.OpenApi.JsonSchemaType.String, Format = "uri-reference" }
                });
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> Handle(
        HttpContext context,
        ICommandBus commandBus)
    {
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CreateWorkItemRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;

        var request = auditedRequest.Body;
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");

        var command = new CreateWorkItemCommand(
            request.Title ?? string.Empty,
            request.Description ?? string.Empty,
            request.Kind,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!),
            request.PlanId,
            request.Difficulty);
        var result = await commandBus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var id))
            return ApiProblems.FromError(context, result.Error);

        var response = new WorkItemIdApiResponse(id.Id);
        return TypedResults.Created($"/api/work-items/{id.Id}", response);
    }

    private sealed record CreateWorkItemRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Title,
        string? Description,
        WorkItemKind Kind,
        Guid? PlanId = null,
        WorkItemDifficulty? Difficulty = null);
}
