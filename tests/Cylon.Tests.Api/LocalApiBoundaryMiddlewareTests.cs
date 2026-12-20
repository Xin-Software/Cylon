using System.Text;
using System.Text.Json;
using Cylon.Api;
using Microsoft.AspNetCore.Http;

namespace Cylon.Tests.Api;

public sealed class LocalApiBoundaryMiddlewareTests
{
    [Theory]
    [InlineData(400, "[]", "invalid_request")]
    [InlineData(400, "\"error\"", "invalid_request")]
    [InlineData(400, "null", "invalid_request")]
    [InlineData(400, "123", "invalid_request")]
    [InlineData(500, "[]", "internal_error")]
    [InlineData(500, "\"error\"", "internal_error")]
    [InlineData(500, "null", "internal_error")]
    [InlineData(500, "123", "internal_error")]
    public async Task InvokeAsync_WithNonObjectJsonError_WritesProblemDetails(
        int statusCode,
        string responseBody,
        string expectedCode)
    {
        var (context, body) = await InvokeAsync(statusCode, responseBody);

        Assert.Equal(statusCode, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);

        using var document = JsonDocument.Parse(body.ToArray());
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(statusCode, root.GetProperty("status").GetInt32());
        Assert.Equal(expectedCode, root.GetProperty("code").GetString());
        Assert.Equal(context.TraceIdentifier, root.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task InvokeAsync_WithApiProblemDetails_PassesResponseThrough()
    {
        const string problemJson =
            """{"type":"https://cylon.local/problems/not_found","title":"The requested resource was not found.","status":404,"code":"not_found","traceId":"original-trace"}""";

        var (context, body) = await InvokeAsync(
            404,
            problemJson,
            contentType: "application/problem+json");

        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        Assert.Equal(problemJson, Encoding.UTF8.GetString(body.ToArray()));
    }

    private static async Task<(DefaultHttpContext Context, MemoryStream Body)> InvokeAsync(
        int statusCode,
        string responseBody,
        string? contentType = "application/json")
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("localhost");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/example";
        context.Request.Scheme = "http";
        context.TraceIdentifier = "trace-123";

        var body = new MemoryStream();
        context.Response.Body = body;

        var middleware = new LocalApiBoundaryMiddleware(async httpContext =>
        {
            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.ContentType = contentType;
            var bytes = Encoding.UTF8.GetBytes(responseBody);
            await httpContext.Response.Body.WriteAsync(bytes);
        });

        var exception = await Record.ExceptionAsync(() => middleware.InvokeAsync(context));
        Assert.Null(exception);

        body.Position = 0;
        return (context, body);
    }
}
