using System.Globalization;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;

namespace Cylon.Api.WorkItems;

internal static class ListWorkItemsEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", Handle)
            .WithName("ListWorkItems")
            .Produces<PagedWorkItemsApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .WithOpenApi(operation =>
            {
                operation.Parameters.Add(new Microsoft.OpenApi.Models.OpenApiParameter
                {
                    Name = "page",
                    In = Microsoft.OpenApi.Models.ParameterLocation.Query,
                    Required = false,
                    Schema = new Microsoft.OpenApi.Models.OpenApiSchema { Type = "integer", Default = 1 }
                });
                operation.Parameters.Add(new Microsoft.OpenApi.Models.OpenApiParameter
                {
                    Name = "pageSize",
                    In = Microsoft.OpenApi.Models.ParameterLocation.Query,
                    Required = false,
                    Schema = new Microsoft.OpenApi.Models.OpenApiSchema { Type = "integer", Default = 25, Maximum = 100 }
                });
                foreach (var filter in new[] { "status", "kind", "parentId" })
                {
                    operation.Parameters.Add(new Microsoft.OpenApi.Models.OpenApiParameter
                    {
                        Name = filter,
                        In = Microsoft.OpenApi.Models.ParameterLocation.Query,
                        Required = false,
                        Schema = new Microsoft.OpenApi.Models.OpenApiSchema
                        {
                            Type = filter == "parentId" ? "string" : "string",
                            Format = filter == "parentId" ? "uuid" : null
                        }
                    });
                }

                return operation;
            });
    }

    private static async Task<IResult> Handle(HttpContext context, IQueryBus queryBus)
    {
        if (!WorkItemEndpointSupport.TrySingleQuery(context, "page", out var pageText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "pageSize", out var pageSizeText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "status", out var statusText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "kind", out var kindText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "parentId", out var parentIdText))
            return InvalidQuery(context);

        var page = 1;
        var pageSize = 25;
        if ((pageText is not null && !int.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page))
            || (pageSizeText is not null && !int.TryParse(pageSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize))
            || page < 1
            || pageSize is < 1 or > 100)
            return InvalidQuery(context);

        WorkItemStatus? status = null;
        if (statusText is not null)
        {
            if (!WorkItemEndpointSupport.TryEnum(statusText, out WorkItemStatus parsed))
                return InvalidQuery(context);
            status = parsed;
        }

        WorkItemKind? kind = null;
        if (kindText is not null)
        {
            if (!WorkItemEndpointSupport.TryEnum(kindText, out WorkItemKind parsed))
                return InvalidQuery(context);
            kind = parsed;
        }

        WorkItemId? parentId = null;
        if (parentIdText is not null)
        {
            if (!Guid.TryParse(parentIdText, out var value) || value == Guid.Empty)
                return InvalidQuery(context);
            parentId = new WorkItemId(value);
        }

        var query = new ListWorkItemsQuery(page, pageSize, status, kind, parentId);
        var result = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(query, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var response))
            return ApiProblems.FromError(context, result.Error);

        return TypedResults.Ok(new PagedWorkItemsApiResponse(
            response.Page,
            response.PageSize,
            response.TotalCount,
            response.UnfilteredTotalCount,
            response.TotalPages,
            response.Items.Select(WorkItemApiResponse.From).ToArray()));
    }

    private static IResult InvalidQuery(HttpContext context) =>
        ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "List query values are invalid.");
}
