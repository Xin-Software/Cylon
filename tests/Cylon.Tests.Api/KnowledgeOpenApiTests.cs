using System.Net;
using System.Text.Json;

namespace Cylon.Tests.Api;

public sealed class KnowledgeOpenApiTests
{
    private const string Root = "/api/knowledge";

    [Fact]
    public async Task OpenApi_DescribesCallerAttributionForKnowledgeWritesAndNoIdentityForQueries()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        foreach (var path in root.GetProperty("paths").EnumerateObject().Where(path => path.Name.StartsWith(Root + "/")))
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var workspace = Assert.Single(operation.Value.GetProperty("parameters").EnumerateArray(),
                    parameter => parameter.GetProperty("name").GetString() == "X-Cylon-Workspace");
                Assert.Equal("header", workspace.GetProperty("in").GetString());
                Assert.True(workspace.GetProperty("required").GetBoolean());
            }
        }
        var reviewQueue = root.GetProperty("paths").GetProperty($"{Root}/reviews/queue").GetProperty("get");
        Assert.Contains(reviewQueue.GetProperty("parameters").EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "continuationToken");
        var documentList = root.GetProperty("paths").GetProperty($"{Root}/documents").GetProperty("get");
        Assert.Contains(
            documentList.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "sourcePath");
        Assert.Contains(
            documentList.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "tag");
        var operations = new (string Path, string Method, string Success, string[] Properties, bool Conditional)[]
        {
            ($"{Root}/concepts", "post", "201", ["reference", "markdown", "title", "description", "type", "tags", "sources", "relationships", "lifecycle", "attribution"], false),
            ($"{Root}/concepts/{{id}}", "put", "200", ["markdown", "title", "description", "type", "tags", "sources", "lifecycle", "attribution"], true),
            ($"{Root}/concepts/{{id}}/move", "post", "200", ["newReference", "attribution"], true),
            ($"{Root}/concepts/{{id}}/reviews", "post", "200", ["outcome", "summary", "findings", "attribution"], true)
        };

        foreach (var (path, method, success, properties, conditional) in operations)
        {
            var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
            var schemaName = operation.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!
                .Split('/').Last();
            var schema = root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
            Assert.Equal(properties.Order(StringComparer.Ordinal),
                schema.GetProperty("properties").EnumerateObject()
                    .Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Contains("attribution", schema.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()));

            var attribution = schema.GetProperty("properties").GetProperty("attribution");
            if (attribution.TryGetProperty("$ref", out var attributionReference))
            {
                var attributionName = attributionReference.GetString()!.Split('/').Last();
                attribution = root.GetProperty("components").GetProperty("schemas").GetProperty(attributionName);
            }
            else if (attribution.TryGetProperty("oneOf", out var variants))
            {
                var attributionReferenceName = variants.EnumerateArray()
                    .First(variant => variant.TryGetProperty("$ref", out _))
                    .GetProperty("$ref").GetString()!.Split('/').Last();
                attribution = root.GetProperty("components").GetProperty("schemas")
                    .GetProperty(attributionReferenceName);
            }
            Assert.Contains("kind", attribution.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()));
            Assert.Equal("string",
                attribution.GetProperty("properties").GetProperty("kind").GetProperty("type").GetString());

            var parameters = operation.GetProperty("parameters").EnumerateArray().ToArray();
            Assert.Contains(parameters, parameter =>
                parameter.GetProperty("name").GetString() == "Origin"
                && parameter.GetProperty("required").GetBoolean());
            Assert.DoesNotContain(parameters, parameter =>
                parameter.GetProperty("name").GetString() == "X-Cylon-Client");
            if (conditional)
            {
                var ifMatch = Assert.Single(parameters, parameter =>
                    parameter.GetProperty("name").GetString() == "If-Match");
                Assert.True(ifMatch.GetProperty("required").GetBoolean());
            }

            Assert.True(operation.GetProperty("responses").TryGetProperty(success, out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("400", out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("415", out _));
        }

        var createOperation = root.GetProperty("paths").GetProperty($"{Root}/concepts").GetProperty("post");
        var createSchemaName = createOperation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!
            .Split('/').Last();
        var relationshipsSchema = root.GetProperty("components").GetProperty("schemas")
            .GetProperty(createSchemaName).GetProperty("properties").GetProperty("relationships");
        var relationshipItem = relationshipsSchema.GetProperty("items");
        var relationshipSchemaName = relationshipItem.GetProperty("$ref").GetString()!.Split('/').Last();
        var relationshipSchema = root.GetProperty("components").GetProperty("schemas")
            .GetProperty(relationshipSchemaName);
        Assert.Equal(["relation", "targetId"],
            relationshipSchema.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal("string",
            relationshipSchema.GetProperty("properties").GetProperty("targetId").GetProperty("type").GetString());
        Assert.Equal("uuid",
            relationshipSchema.GetProperty("properties").GetProperty("targetId").GetProperty("format").GetString());
        Assert.Equal("string",
            relationshipSchema.GetProperty("properties").GetProperty("relation").GetProperty("type").GetString());

        var queryOperations = new[]
        {
            $"{Root}/search",
            $"{Root}/relationships/query",
            $"{Root}/relationships/history",
            $"{Root}/relationships/source-impact",
            $"{Root}/relationships/path",
            $"{Root}/relationships/shared-sources"
        };
        foreach (var path in queryOperations)
        {
            var operation = root.GetProperty("paths").GetProperty(path).GetProperty("post");
            var parameters = operation.GetProperty("parameters").EnumerateArray().ToArray();
            Assert.Contains(parameters, parameter =>
                parameter.GetProperty("name").GetString() == "Origin"
                && parameter.GetProperty("required").GetBoolean());
            Assert.DoesNotContain(parameters, parameter =>
                parameter.GetProperty("name").GetString() == "X-Cylon-Client");
            var schemaName = operation.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!
                .Split('/').Last();
            Assert.DoesNotContain("attribution",
                root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName)
                    .GetProperty("properties").EnumerateObject().Select(property => property.Name));
        }
    }
}
