using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.Plans;

internal static class CreatePlanEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/", Handle)
            .WithName("CreatePlan")
            .WithSummary("Create a plan")
            .WithDescription("Create a plan from its title, body, and required caller attribution. The response includes the new plan ID and a Location header.")
            .Accepts<CreatePlanRequest>("application/json")
            .Produces<PlanIdApiResponse>(StatusCodes.Status201Created)
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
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
                    Description = "Relative URI of the created plan.",
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.String,
                        Format = "uri-reference"
                    }
                });
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> Handle(HttpContext context, ICommandBus commandBus)
    {
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CreatePlanRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Body is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A plan title and body are required.");
        var command = new CreatePlanCommand(request.Title ?? string.Empty, request.Body,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!));
        var result = await commandBus.SendAsync<CreatePlanCommand, PlanIdResponse>(command, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var id))
            return ApiProblems.FromError(context, result.Error, "plan");
        return TypedResults.Created($"/api/plans/{id.Id}", new PlanIdApiResponse(id.Id));
    }

    private sealed record CreatePlanRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Title,
        string? Body);
}
