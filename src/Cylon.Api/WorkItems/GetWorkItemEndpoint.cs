using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class GetWorkItemEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{id}", Handle)
            .WithName("GetWorkItem")
            .WithSummary("Get a work item")
            .WithDescription("Read one work item by ID, including its current version and verification details. Use the returned ETag as If-Match for a later mutation.")
            .Produces<WorkItemApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeWorkItemETag();
    }

    private static async Task<IResult> Handle(
        Guid id,
        HttpContext context,
        IQueryBus queryBus)
    {
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");

        var query = new GetWorkItemQuery(id);
        var result = await queryBus.GetAsync<GetWorkItemQuery, WorkItemReadModel>(query, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var item))
            return ApiProblems.FromError(context, result.Error);

        context.Response.Headers.ETag = $"\"{item.Version}\"";
        return TypedResults.Ok(WorkItemApiResponse.From(item));
    }
}
