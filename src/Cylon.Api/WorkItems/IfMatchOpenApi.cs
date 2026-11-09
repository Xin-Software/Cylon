namespace Cylon.Api.WorkItems;

internal static class IfMatchOpenApi
{
    public static RouteHandlerBuilder DescribeClientHeader(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
            {
                Name = "X-Cylon-Client",
                In = Microsoft.OpenApi.ParameterLocation.Header,
                Required = true,
                Description = "Selects local audit attribution, not an authenticated identity.",
                Schema = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    Enum =
                    [
                        System.Text.Json.Nodes.JsonValue.Create("browser")!,
                        System.Text.Json.Nodes.JsonValue.Create("agent")!
                    ]
                }
            });
            return Task.CompletedTask;
        });

    public static RouteHandlerBuilder DescribeIfMatch(this RouteHandlerBuilder endpoint) =>
        endpoint
            .DescribeClientHeader()
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = "If-Match",
                    In = Microsoft.OpenApi.ParameterLocation.Header,
                    Required = true,
                    Description = "One quoted, positive work item version.",
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.String,
                        Pattern = "^\\\"[1-9][0-9]*\\\"$"
                    }
                });
                return Task.CompletedTask;
            });
}
