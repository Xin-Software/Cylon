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

    [Fact]
    public async Task OpenApi_DescribesEveryBusinessOperationAndExcludesInternalRoutes()
    {
        using var factory = new ApiFactory(environment: "Production", controlToken: "test-token");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var expectedOperations = new (string Path, string Method, string Success)[]
        {
            ("/api/work-items", "get", "200"),
            ("/api/work-items", "post", "201"),
            ("/api/work-items/{id}", "get", "200"),
            ("/api/work-items/{id}/ready", "post", "200"),
            ("/api/work-items/{id}/cancel", "post", "200"),
            ("/api/work-items/{id}/dependencies", "put", "200"),
            ("/api/work-items/{id}/verification-criteria", "put", "200"),
            ("/api/work-items/{id}/decomposition", "post", "200"),
            ("/api/plans", "get", "200"),
            ("/api/plans", "post", "201"),
            ("/api/plans/{id}", "get", "200"),
            ("/api/plans/{id}/title", "put", "200"),
            ("/api/plans/{id}/body", "put", "200"),
            ("/api/plans/{id}/checklist", "post", "200"),
            ("/api/plans/{id}/checklist/{itemId}", "put", "200"),
            ("/api/plans/{id}/checklist/{itemId}", "delete", "200"),
            ("/api/plans/{id}/checklist/order", "put", "200"),
            ("/api/plans/{id}/checklist/{itemId}/checked", "put", "200"),
            ("/api/plans/{id}/agreement", "post", "200"),
            ("/api/plans/{id}/withdrawal", "post", "200"),
            ("/api/plans/{id}/close", "post", "200"),
            ("/api/plans/{id}/abandon", "post", "200"),
            ("/api/knowledge/imports", "post", "200"),
            ("/api/knowledge/documents", "get", "200"),
            ("/api/knowledge/documents/by-reference", "get", "200"),
            ("/api/knowledge/search", "post", "200"),
            ("/api/knowledge/relationships/query", "post", "200"),
            ("/api/knowledge/relationships/history", "post", "200"),
            ("/api/knowledge/relationships/source-impact", "post", "200"),
            ("/api/knowledge/relationships/path", "post", "200"),
            ("/api/knowledge/relationships/shared-sources", "post", "200"),
            ("/api/knowledge/documents/by-reference/revisions", "get", "200"),
            ("/api/knowledge/concepts", "post", "201"),
            ("/api/knowledge/concepts/{id}", "put", "200"),
            ("/api/knowledge/concepts/{id}/move", "post", "200")
        };
        var actualOperations = paths.EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Where(operation => operation.Name is "get" or "post" or "put" or "delete")
                .Select(operation => (Path: path.Name, Method: operation.Name)))
            .OrderBy(operation => operation.Path, StringComparer.Ordinal)
            .ThenBy(operation => operation.Method, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            expectedOperations
                .Select(operation => (operation.Path, operation.Method))
                .OrderBy(operation => operation.Path, StringComparer.Ordinal)
                .ThenBy(operation => operation.Method, StringComparer.Ordinal),
            actualOperations);

        foreach (var (path, method, successStatus) in expectedOperations)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.True(operation.TryGetProperty("summary", out var summary), $"{method} {path} has no summary.");
            Assert.False(string.IsNullOrWhiteSpace(summary.GetString()), $"{method} {path} has an empty summary.");
            Assert.True(operation.TryGetProperty("description", out var description), $"{method} {path} has no description.");
            Assert.False(string.IsNullOrWhiteSpace(description.GetString()), $"{method} {path} has an empty description.");
            AssertResponseSchema(operation, successStatus, "application/json");
            AssertProblemSchema(operation, "400");
            AssertProblemSchema(operation, "500");
            AssertPathParameters(operation, path);
        }

        var bodyProperties = new (string Path, string Method, string[] Properties)[]
        {
            ("/api/work-items", "post", ["title", "description", "kind"]),
            ("/api/work-items/{id}/ready", "post", []),
            ("/api/work-items/{id}/cancel", "post", ["reason"]),
            ("/api/work-items/{id}/dependencies", "put", ["dependencies"]),
            ("/api/work-items/{id}/verification-criteria", "put", ["verificationCriteria"]),
            ("/api/work-items/{id}/decomposition", "post", ["children"]),
            ("/api/plans", "post", ["title", "body"]),
            ("/api/plans/{id}/title", "put", ["title", "expectedRevision"]),
            ("/api/plans/{id}/body", "put", ["body", "expectedRevision"]),
            ("/api/plans/{id}/checklist", "post", ["text", "expectedRevision"]),
            ("/api/plans/{id}/checklist/{itemId}", "put", ["text", "expectedRevision"]),
            ("/api/plans/{id}/checklist/{itemId}", "delete", ["expectedRevision"]),
            ("/api/plans/{id}/checklist/order", "put", ["itemIds", "expectedRevision"]),
            ("/api/plans/{id}/checklist/{itemId}/checked", "put", ["isChecked", "expectedRevision"]),
            ("/api/plans/{id}/agreement", "post", ["expectedRevision"]),
            ("/api/plans/{id}/withdrawal", "post", ["expectedRevision"]),
            ("/api/plans/{id}/close", "post", ["expectedRevision"]),
            ("/api/plans/{id}/abandon", "post", ["expectedRevision"]),
            ("/api/knowledge/imports", "post", ["confirm"]),
            ("/api/knowledge/search", "post", ["text", "mode", "pathPrefix", "conceptType", "lifecycle", "pageSize", "page", "continuationToken"]),
            ("/api/knowledge/relationships/query", "post", ["reference", "direction", "relation", "pageSize", "continuationToken"]),
            ("/api/knowledge/relationships/history", "post", ["reference", "direction", "relation", "pageSize", "continuationToken"]),
            ("/api/knowledge/relationships/source-impact", "post", ["sourceReference", "maxDepth"]),
            ("/api/knowledge/relationships/path", "post", ["fromReference", "toReference", "direction", "relation", "maxDepth"]),
            ("/api/knowledge/relationships/shared-sources", "post", ["reference", "pageSize", "continuationToken"]),
            ("/api/knowledge/concepts", "post", ["reference", "markdown", "metadata", "conceptType", "lifecycle"]),
            ("/api/knowledge/concepts/{id}", "put", ["markdown", "metadata", "conceptType", "lifecycle"]),
            ("/api/knowledge/concepts/{id}/move", "post", ["newReference"])
        };

        foreach (var (path, method, properties) in bodyProperties)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            var requestBody = operation.GetProperty("requestBody");
            Assert.True(requestBody.GetProperty("required").GetBoolean(), $"{method} {path} must require its JSON body.");
            AssertSchemaProperties(root, requestBody.GetProperty("content").GetProperty("application/json")
                .GetProperty("schema"), properties);
        }
        AssertOptionalSchemaProperty(root,
            paths.GetProperty("/api/knowledge/imports").GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                .GetProperty("schema"),
            "confirm");

        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents").GetProperty("get"),
            ("pathPrefix", "string", false), ("pageSize", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference").GetProperty("get"),
            ("reference", "string", true), ("revision", "integer", false), ("firstLine", "integer", false),
            ("lastLine", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference/revisions").GetProperty("get"),
            ("reference", "string", true));

        AssertMutationHeaders(paths, "/api/work-items", "post", requiresIfMatch: false);
        foreach (var (path, method) in new[]
        {
            ("/api/work-items/{id}/ready", "post"),
            ("/api/work-items/{id}/cancel", "post"),
            ("/api/work-items/{id}/dependencies", "put"),
            ("/api/work-items/{id}/verification-criteria", "put"),
            ("/api/work-items/{id}/decomposition", "post"),
            ("/api/plans", "post"),
            ("/api/plans/{id}/title", "put"),
            ("/api/plans/{id}/body", "put"),
            ("/api/plans/{id}/checklist", "post"),
            ("/api/plans/{id}/checklist/{itemId}", "put"),
            ("/api/plans/{id}/checklist/{itemId}", "delete"),
            ("/api/plans/{id}/checklist/order", "put"),
            ("/api/plans/{id}/checklist/{itemId}/checked", "put"),
            ("/api/plans/{id}/agreement", "post"),
            ("/api/plans/{id}/withdrawal", "post"),
            ("/api/plans/{id}/close", "post"),
            ("/api/plans/{id}/abandon", "post"),
            ("/api/knowledge/imports", "post"),
            ("/api/knowledge/search", "post"),
            ("/api/knowledge/relationships/query", "post"),
            ("/api/knowledge/relationships/history", "post"),
            ("/api/knowledge/relationships/source-impact", "post"),
            ("/api/knowledge/relationships/path", "post"),
            ("/api/knowledge/relationships/shared-sources", "post"),
            ("/api/knowledge/concepts", "post"),
            ("/api/knowledge/concepts/{id}", "put"),
            ("/api/knowledge/concepts/{id}/move", "post")
        })
            AssertMutationHeaders(paths, path, method, requiresIfMatch: path.Contains("{id}", StringComparison.Ordinal));

        AssertResponseHeader(paths.GetProperty("/api/knowledge/documents/by-reference").GetProperty("get"), "200", "ETag");
        var createConcept = paths.GetProperty("/api/knowledge/concepts").GetProperty("post");
        AssertResponseHeader(createConcept, "201", "ETag");
        AssertResponseHeader(createConcept, "201", "Location");
        foreach (var path in new[] { "/api/knowledge/concepts/{id}", "/api/knowledge/concepts/{id}/move" })
        {
            var operation = paths.GetProperty(path).GetProperty(path.EndsWith("/move", StringComparison.Ordinal) ? "post" : "put");
            foreach (var status in new[] { "404", "409", "412", "415", "428" })
                AssertProblemSchema(operation, status);
            AssertResponseHeader(operation, "200", "ETag");
        }

        foreach (var path in new[]
        {
            "/api/knowledge/search",
            "/api/knowledge/relationships/query",
            "/api/knowledge/relationships/history",
            "/api/knowledge/relationships/source-impact",
            "/api/knowledge/relationships/path",
            "/api/knowledge/relationships/shared-sources"
        })
            AssertProblemSchema(paths.GetProperty(path).GetProperty("post"), "415");
    }

    private static void AssertResponseSchema(JsonElement operation, string status, string contentType)
    {
        var schema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty(contentType).GetProperty("schema");
        Assert.True(schema.ValueKind is JsonValueKind.Object);
    }

    private static void AssertProblemSchema(JsonElement operation, string status)
    {
        var schemaReference = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/problem+json")
            .GetProperty("schema").GetProperty("$ref").GetString();
        Assert.EndsWith("/ApiProblemDetails", schemaReference, StringComparison.Ordinal);
    }

    private static void AssertResponseHeader(JsonElement operation, string status, string headerName)
    {
        var headers = operation.GetProperty("responses").GetProperty(status).GetProperty("headers");
        Assert.True(headers.TryGetProperty(headerName, out _), $"{status} response does not describe {headerName}.");
    }

    private static void AssertPathParameters(JsonElement operation, string path)
    {
        var expectedNames = path.Split('{').Skip(1)
            .Select(parameter => parameter.Split('}')[0])
            .ToArray();
        var actualParameters = operation.TryGetProperty("parameters", out var parameters)
            ? parameters.EnumerateArray()
                .Where(parameter => parameter.GetProperty("in").GetString() == "path")
                .ToArray()
            : [];
        Assert.Equal(expectedNames.Order(StringComparer.Ordinal),
            actualParameters.Select(parameter => parameter.GetProperty("name").GetString()!)
                .Order(StringComparer.Ordinal));
        Assert.All(actualParameters, parameter => Assert.True(parameter.GetProperty("required").GetBoolean()));
    }

    private static void AssertSchemaProperties(JsonElement root, JsonElement schema, string[] expectedProperties)
    {
        if (schema.TryGetProperty("$ref", out var reference))
            schema = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(reference.GetString()!.Split('/').Last());
        IEnumerable<string> properties = schema.TryGetProperty("properties", out var schemaProperties)
            ? schemaProperties.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
            : Array.Empty<string>();
        Assert.Equal(expectedProperties.Order(StringComparer.Ordinal), properties);
    }

    private static void AssertOptionalSchemaProperty(JsonElement root, JsonElement schema, string propertyName)
    {
        if (schema.TryGetProperty("$ref", out var reference))
            schema = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(reference.GetString()!.Split('/').Last());
        var requiredProperties = schema.TryGetProperty("required", out var required)
            ? required.EnumerateArray().Select(property => property.GetString())
            : Array.Empty<string?>();
        Assert.DoesNotContain(propertyName, requiredProperties);
    }

    private static void AssertQueryParameters(JsonElement operation, params (string Name, string Type, bool Required)[] expected)
    {
        var parameters = operation.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, parameters.Length);
        foreach (var (name, type, required) in expected)
        {
            var parameter = Assert.Single(parameters, value => value.GetProperty("name").GetString() == name);
            Assert.Equal("query", parameter.GetProperty("in").GetString());
            Assert.Equal(required, parameter.TryGetProperty("required", out var isRequired) && isRequired.GetBoolean());
            Assert.Equal(type, parameter.GetProperty("schema").GetProperty("type").GetString());
        }
    }

    private static void AssertMutationHeaders(JsonElement paths, string path, string method, bool requiresIfMatch)
    {
        var parameters = paths.GetProperty(path).GetProperty(method).GetProperty("parameters").EnumerateArray();
        Assert.Contains(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
        var origin = Assert.Single(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "Origin"
            && parameter.GetProperty("in").GetString() == "header");
        Assert.False(origin.TryGetProperty("required", out var originRequired) && originRequired.GetBoolean());
        Assert.Equal(requiresIfMatch, parameters.Any(parameter =>
            parameter.GetProperty("name").GetString() == "If-Match"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean()));
    }
}
