namespace Cylon.Api.WorkItems;

internal static class IfMatchOpenApi
{
    public const string PositiveInt32Pattern =
        "^\\\"(?:[1-9][0-9]{0,8}|1[0-9]{9}|20[0-9]{8}|21[0-3][0-9]{7}|214[0-6][0-9]{6}|2147[0-3][0-9]{5}|21474[0-7][0-9]{4}|214748[0-2][0-9]{3}|2147483[0-5][0-9]{2}|21474836[0-3][0-9]|214748364[0-7])\\\"$";

    public static RouteHandlerBuilder DescribeClientHeader(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
            {
                Name = "X-Cylon-Client",
                In = Microsoft.OpenApi.ParameterLocation.Header,
                Required = true,
                Description = "Labels a request as browser or agent. This does not authenticate the caller; audited writes use the value to select an actor.",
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
            operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
            {
                Name = "Origin",
                In = Microsoft.OpenApi.ParameterLocation.Header,
                Required = false,
                Description = "Required for browser requests. Any supplied Origin must match the API origin; agent requests can omit it.",
                Schema = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    Format = "uri"
                }
            });
            return Task.CompletedTask;
        });

    public static RouteHandlerBuilder DescribeIfMatch(
        this RouteHandlerBuilder endpoint, string resource = "work item") =>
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
                    Description = $"One quoted, positive {resource} version.",
                    Schema = new Microsoft.OpenApi.OpenApiSchema
                    {
                        Type = Microsoft.OpenApi.JsonSchemaType.String,
                        Pattern = PositiveInt32Pattern
                    }
                });
                return Task.CompletedTask;
            });
}
