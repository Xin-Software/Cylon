using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Results;

namespace Cylon.Api.Plans;

internal static class ListPlansEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/", Handle)
            .WithName("ListPlans")
            .WithSummary("List plans")
            .WithDescription("Read a page of plans, optionally filtered by status. Page defaults to 1 and pageSize defaults to 25, with a maximum of 100.")
            .Produces<PagedPlansApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = "page",
                    In = Microsoft.OpenApi.ParameterLocation.Query,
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
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.Integer,
                        Default = JsonNode.Parse("25"),
                        Minimum = "1",
                        Maximum = "100"
                    }
                });
                var status = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    Enum = Enum.GetNames<PlanStatus>()
                        .Select(name => JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(name))!)
                        .ToArray()
                };
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = "status",
                    In = Microsoft.OpenApi.ParameterLocation.Query,
                    Schema = status
                });
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> Handle(HttpContext context, IQueryBus queryBus)
    {
        if (!WorkItemEndpointSupport.TrySingleQuery(context, "page", out var pageText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "pageSize", out var pageSizeText)
            || !WorkItemEndpointSupport.TrySingleQuery(context, "status", out var statusText))
            return InvalidQuery(context);
        var page = 1;
        var pageSize = 25;
        if ((pageText is not null && !int.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page))
            || (pageSizeText is not null && !int.TryParse(pageSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize))
            || page < 1 || pageSize is < 1 or > 100)
            return InvalidQuery(context);
        PlanStatus? status = null;
        if (statusText is not null)
        {
            if (!WorkItemEndpointSupport.TryEnum(statusText, out PlanStatus parsed))
                return InvalidQuery(context);
            status = parsed;
        }
        var query = new ListPlansQuery(page, pageSize, status);
        var result = await queryBus.GetAsync<ListPlansQuery, PagedResponse<PlanReadModel>>(query, context.RequestAborted);
        if (!result.IsSuccessGetValue(out var response))
            return ApiProblems.FromError(context, result.Error, "plan");
        return TypedResults.Ok(new PagedPlansApiResponse(response.Page, response.PageSize,
            response.TotalCount, response.TotalPages, response.Items.Select(PlanApiResponse.From).ToArray()));
    }

    private static IResult InvalidQuery(HttpContext context) =>
        ApiProblems.Create(context, StatusCodes.Status400BadRequest,
            "invalid_request", "List query values are invalid.");
}
