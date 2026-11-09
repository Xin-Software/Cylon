using Cylon.Application.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Api.WorkItems;

internal static class GetWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{id}", Handle)
            .WithName("GetWorkItem")
            .Produces<WorkItemApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .WithOpenApi(operation =>
            {
                operation.Responses["200"].Headers["ETag"] = new Microsoft.OpenApi.Models.OpenApiHeader
                {
                    Description = "Quoted positive version of the returned work item.",
                    Schema = new Microsoft.OpenApi.Models.OpenApiSchema
                    {
                        Type = "string",
                        Pattern = "^\\\"[1-9][0-9]*\\\"$"
                    }
                };
                return operation;
            });
    }

    private static async Task<IResult> Handle(
        Guid id,
        HttpContext context,
        IQueryBus queryBus)
    {
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");

        var query = new GetWorkItemQuery(new WorkItemId(id));
        var result = await queryBus.GetAsync<GetWorkItemQuery, WorkItemReadModel>(query, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var item))
            return ApiProblems.FromError(context, result.Error);

        context.Response.Headers.ETag = $"\"{item.Version}\"";
        return TypedResults.Ok(WorkItemApiResponse.From(item));
    }
}
