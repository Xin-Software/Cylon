using System.Globalization;
using System.Text.Json;
using Cylon.Application.Contracts.WorkItems;
using System.Text.Json.Nodes;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class ListWorkItemsEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", Handle)
            .WithName("ListWorkItems")
            .WithSummary("List work items")
            .WithDescription("Read a page of work items. Optional status, kind, and parentId filters narrow the results; page defaults to 1 and pageSize defaults to 25, with a maximum of 100.")
            .Produces<PagedWorkItemsApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = "page",
                    In = Microsoft.OpenApi.ParameterLocation.Query,
                    Required = false,
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.Integer,
                        Default = JsonNode.Parse("1"),
                        Minimum = "1"
                    }
                });
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = "pageSize",
                    In = Microsoft.OpenApi.ParameterLocation.Query,
                    Required = false,
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.Integer,
                        Default = JsonNode.Parse("25"),
                        Minimum = "1",
                        Maximum = "100"
                    }
                });
                foreach (var filter in new[] { "status", "kind", "parentId" })
                {
                    var schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.String
                    };
                    if (filter == "status")
                        schema.Enum = Enum.GetNames<WorkItemStatus>()
                            .Select(name => JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(name))!)
                            .ToArray();
                    else if (filter == "kind")
                        schema.Enum = Enum.GetNames<WorkItemKind>()
                            .Select(name => JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(name))!)
                            .ToArray();
                    else
                        schema.Format = "uuid";

                    operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                    {
                        Name = filter,
                        In = Microsoft.OpenApi.ParameterLocation.Query,
                        Required = false,
                        Schema = schema
                    });
                }

                return Task.CompletedTask;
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

        Guid? parentId = null;
        if (parentIdText is not null)
        {
            if (!Guid.TryParse(parentIdText, out var value) || value == Guid.Empty)
                return InvalidQuery(context);
            parentId = value;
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
