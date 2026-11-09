namespace Cylon.Api.WorkItems;

internal static class IfMatchOpenApi
{
    public static RouteHandlerBuilder DescribeIfMatch(this RouteHandlerBuilder endpoint) =>
        endpoint.WithOpenApi(operation =>
        {
            operation.Parameters.Add(new Microsoft.OpenApi.Models.OpenApiParameter
            {
                Name = "If-Match",
                In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                Required = true,
                Description = "One quoted, positive work item version.",
                Schema = new Microsoft.OpenApi.Models.OpenApiSchema
                {
                    Type = "string",
                    Pattern = "^\\\"[1-9][0-9]*\\\"$"
                }
            });
            operation.Parameters.Add(new Microsoft.OpenApi.Models.OpenApiParameter
            {
                Name = "X-Cylon-Client",
                In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                Required = true,
                Description = "Selects local audit attribution, not an authenticated identity.",
                Schema = new Microsoft.OpenApi.Models.OpenApiSchema
                {
                    Type = "string",
                    Enum = [System.Text.Json.JsonSerializer.SerializeToNode("browser"), System.Text.Json.JsonSerializer.SerializeToNode("agent")]
                }
            });
            return operation;
        });
}
