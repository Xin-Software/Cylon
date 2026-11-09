using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cylon.Tests.Api;

public sealed class ApiDocumentationTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Scalar_ReturnsHtmlWithTheCanonicalDocumentUrl(string environment)
    {
        using var factory = new ApiFactory(environment: environment);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/scalar");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Scalar", html, StringComparison.Ordinal);
        Assert.Matches("\"url\"\\s*:\\s*\"/?openapi/v1\\.json\"", html);
    }

    [Theory]
    [InlineData("Development", "/openapi")]
    [InlineData("Development", "/openapi/v1.json")]
    [InlineData("Production", "/openapi")]
    [InlineData("Production", "/openapi/v1.json")]
    public async Task OpenApi_ReturnsJsonDirectlyWithTheBusinessRoutes(string environment, string path)
    {
        using var factory = new ApiFactory(environment: environment);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Headers.Location);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.StartsWith("3.", document.RootElement.GetProperty("openapi").GetString());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/work-items", out _));
        Assert.True(paths.TryGetProperty("/api/plans", out _));
        Assert.True(paths.TryGetProperty("/api/knowledge/documents", out _));
    }
}
