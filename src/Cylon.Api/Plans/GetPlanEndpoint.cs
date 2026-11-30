using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.Plans;

internal static class GetPlanEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{id}", Handle)
            .WithName("GetPlan")
            .WithSummary("Get a plan")
            .WithDescription("Read one plan by ID, including its checklist, status, content revision, and aggregate version. Use the returned ETag as If-Match for a later mutation.")
            .Produces<PlanApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Responses ??= [];
                var response = operation.Responses.GetValueOrDefault("200") as Microsoft.OpenApi.OpenApiResponse
                    ?? new Microsoft.OpenApi.OpenApiResponse { Description = "Success" };
                response.Headers ??= new Dictionary<string, Microsoft.OpenApi.IOpenApiHeader>();
                operation.Responses["200"] = response;
                response.Headers.Add("ETag", new Microsoft.OpenApi.OpenApiHeader
                {
                    Description = "Quoted positive version of the returned plan.",
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.String,
                        Pattern = "^\\\"[1-9][0-9]*\\\"$"
                    }
                });
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, IQueryBus queryBus)
    {
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "The plan ID must not be empty.");
        var result = await queryBus.GetAsync<GetPlanQuery, PlanReadModel>(new GetPlanQuery(id), context.RequestAborted);
        if (!result.IsSuccessGetValue(out var plan))
            return ApiProblems.FromError(context, result.Error, "plan");
        context.Response.Headers.ETag = $"\"{plan.Version}\"";
        return TypedResults.Ok(PlanApiResponse.From(plan));
    }
}
