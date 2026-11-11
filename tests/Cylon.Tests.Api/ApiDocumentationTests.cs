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
            ("/api/work-items/{id}/unblock", "post", "200"),
            ("/api/work-items/{id}/executions", "get", "200"),
            ("/api/work-items/{id}/executions", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/complete", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/success", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/failure", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/decompose", "post", "200"),
            ("/api/work-items/{id}/reviews", "get", "200"),
            ("/api/work-items/{id}/cancel", "post", "200"),
            ("/api/work-items/{id}/dependencies", "put", "200"),
            ("/api/work-items/{id}/verification-criteria", "put", "200"),
            ("/api/work-items/{id}/decomposition", "post", "200"),
            ("/api/work-actors/humans", "post", "410"),
            ("/api/work-actors/{id}", "get", "200"),
            ("/api/work-actors/browser", "get", "410"),
            ("/api/work-actors/browser", "put", "410"),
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
            if (path.Contains("/review/", StringComparison.Ordinal))
            {
                Assert.Contains("caller attribution", description.GetString(), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("lowercase human or agent kind", description.GetString(), StringComparison.Ordinal);
                Assert.Contains("optional nonblank label", description.GetString(), StringComparison.Ordinal);
                Assert.Contains("invalid_attribution", description.GetString(), StringComparison.Ordinal);
                Assert.Contains("legacy_attribution_not_supported", description.GetString(), StringComparison.Ordinal);
            }
            if (successStatus == "410")
            {
                AssertProblemSchema(operation, successStatus);
                Assert.Contains("retired", description.GetString(), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("actor_api_retired", description.GetString(), StringComparison.Ordinal);
                Assert.False(operation.TryGetProperty("requestBody", out _),
                    $"{method} {path} must not describe a retired request schema.");
            }
            else
            {
                AssertResponseProperties(root, operation, successStatus, SuccessFields(path, method));
            }
            if (path == "/api/plans/{id}" && method == "get")
                AssertPlanAgreementAttributionSchema(root, operation, successStatus);
            if (path == "/api/work-items/{id}/executions" && method == "get")
                AssertExecutionHistorySchema(root, operation, successStatus);
            if (path == "/api/work-items/{id}/reviews" && method == "get")
                AssertReviewHistorySchema(root, operation, successStatus);
            if (path == "/api/knowledge/documents/by-reference/revisions" && method == "get")
                AssertKnowledgeRevisionHistorySchema(root, operation, successStatus);
            AssertProblemSchema(operation, "400");
            AssertProblemSchema(operation, "500");
            AssertPathParameters(operation, path);
        }

        Assert.Contains(
            "caller attribution",
            paths.GetProperty("/api/work-items").GetProperty("post").GetProperty("description").GetString(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "caller attribution",
            paths.GetProperty("/api/work-items/{id}/ready").GetProperty("post").GetProperty("description").GetString(),
            StringComparison.OrdinalIgnoreCase);

        var bodyProperties = new (string Path, string Method, (string Name, string Type, bool Required)[] Properties)[]
        {
            ("/api/work-items", "post", [
                ("title", "string", true), ("description", "string", true), ("kind", "string", true),
                ("attribution", "object", true)]),
            ("/api/work-items/{id}/ready", "post", [("attribution", "object", true)]),
            ("/api/work-items/{id}/unblock", "post", [("attribution", "object", true)]),
            ("/api/work-items/{id}/cancel", "post", [("reason", "string", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/executions", "post", [
                ("provider", "string", false), ("model", "string", false), ("attribution", "object", true)]),
            ("/api/work-items/{id}/executions/{executionId}/complete", "post", [
                ("outcome", "string", true), ("summary", "string", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/executions/{executionId}/review/success", "post", [
                ("criterionResults", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/executions/{executionId}/review/failure", "post", [
                ("recoveryDecision", "string", true), ("cause", "string", true),
                ("recommendation", "string", true), ("recoveryReason", "string", false),
                ("attribution", "object", true)]),
            ("/api/work-items/{id}/executions/{executionId}/review/decompose", "post", [
                ("cause", "string", true), ("recommendation", "string", true),
                ("recoveryReason", "string", true), ("resolutionIsClear", "boolean", true),
                ("children", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/dependencies", "put", [("dependencies", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/verification-criteria", "put", [
                ("verificationCriteria", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/decomposition", "post", [("children", "array", true), ("attribution", "object", true)]),
            ("/api/plans", "post", [
                ("title", "string", true), ("body", "string", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/title", "put", [
                ("title", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/body", "put", [
                ("body", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist", "post", [
                ("text", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}", "put", [
                ("text", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}", "delete", [
                ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/order", "put", [
                ("itemIds", "array", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}/checked", "put", [
                ("isChecked", "boolean", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/agreement", "post", [
                ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/withdrawal", "post", [
                ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/close", "post", [
                ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/abandon", "post", [
                ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/knowledge/imports", "post", [("confirm", "boolean", false), ("attribution", "object", true)]),
            ("/api/knowledge/search", "post", [
                ("text", "string", true), ("mode", "string", false), ("pathPrefix", "string", false),
                ("conceptType", "string", false), ("lifecycle", "string", false), ("pageSize", "integer", false),
                ("page", "integer", false), ("continuationToken", "string", false)]),
            ("/api/knowledge/relationships/query", "post", [
                ("reference", "string", true), ("direction", "string", false), ("relation", "string", false),
                ("pageSize", "integer", false), ("continuationToken", "string", false)]),
            ("/api/knowledge/relationships/history", "post", [
                ("reference", "string", true), ("direction", "string", false), ("relation", "string", false),
                ("pageSize", "integer", false), ("continuationToken", "string", false)]),
            ("/api/knowledge/relationships/source-impact", "post", [
                ("sourceReference", "string", true), ("maxDepth", "integer", false)]),
            ("/api/knowledge/relationships/path", "post", [
                ("fromReference", "string", true), ("toReference", "string", true), ("direction", "string", false),
                ("relation", "string", false), ("maxDepth", "integer", false)]),
            ("/api/knowledge/relationships/shared-sources", "post", [
                ("reference", "string", true), ("pageSize", "integer", false), ("continuationToken", "string", false)]),
            ("/api/knowledge/concepts", "post", [
                ("reference", "string", true), ("markdown", "string", true), ("metadata", "object", true),
                ("conceptType", "string", true), ("lifecycle", "string", false), ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}", "put", [
                ("markdown", "string", true), ("metadata", "object", true),
                ("conceptType", "string", true), ("lifecycle", "string", true), ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}/move", "post", [
                ("newReference", "string", true), ("attribution", "object", true)])
        };

        foreach (var (path, method, properties) in bodyProperties)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            var requestBody = operation.GetProperty("requestBody");
            Assert.True(requestBody.GetProperty("required").GetBoolean(), $"{method} {path} must require its JSON body.");
            AssertRequestSchema(root, requestBody.GetProperty("content").GetProperty("application/json")
                .GetProperty("schema"), properties, $"{method} {path}");
            if (properties.Any(property => property.Name == "attribution"))
            {
                var requestSchema = ResolveSchema(root, requestBody.GetProperty("content")
                    .GetProperty("application/json").GetProperty("schema"));
                AssertCallerAttributionRequestSchema(root,
                    requestSchema.GetProperty("properties").GetProperty("attribution"));
            }

            if (path == "/api/work-items/{id}/executions" && method == "post")
            {
                var description = operation.GetProperty("description").GetString()!;
                Assert.Contains(
                    "Agent attribution requires nonblank provider and model values.",
                    description,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "Human attribution allows provider and model to be omitted or null.",
                    description,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "The API rejects any non-null provider or model value for human attribution.",
                    description,
                    StringComparison.Ordinal);
            }
        }
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents").GetProperty("get"),
            ("pathPrefix", "string", false), ("pageSize", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference").GetProperty("get"),
            ("reference", "string", true), ("revision", "integer", false), ("firstLine", "integer", false),
            ("lastLine", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference/revisions").GetProperty("get"),
            ("reference", "string", true));
        AssertQueryParameters(paths.GetProperty("/api/work-items").GetProperty("get"),
            ("page", "integer", false), ("pageSize", "integer", false), ("status", "string", false),
            ("kind", "string", false), ("parentId", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/plans").GetProperty("get"),
            ("page", "integer", false), ("pageSize", "integer", false), ("status", "string", false));

        AssertUnsafeApiHeaders(
            paths, "/api/work-items", "post", requiresIfMatch: false, requiresClientLabel: false);
        AssertUnsafeApiHeaders(
            paths, "/api/work-actors/humans", "post", requiresIfMatch: false, requiresClientLabel: false);
        AssertUnsafeApiHeaders(
            paths,
            "/api/work-actors/browser",
            "put",
            requiresIfMatch: false,
            requiresClientLabel: false);
        foreach (var (path, method) in new[]
        {
            ("/api/work-items/{id}/ready", "post"),
            ("/api/work-items/{id}/unblock", "post"),
            ("/api/work-items/{id}/executions/{executionId}/review/success", "post"),
            ("/api/work-items/{id}/executions/{executionId}/review/failure", "post"),
            ("/api/work-items/{id}/executions/{executionId}/review/decompose", "post"),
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
        {
            var isQueryOnlyPost = path.StartsWith("/api/knowledge/relationships/", StringComparison.Ordinal)
                || path == "/api/knowledge/search";
            var isCallerAttributedWorkItemWrite = path is "/api/work-items"
                or "/api/work-items/{id}/ready"
                or "/api/work-items/{id}/unblock"
                or "/api/work-items/{id}/executions"
                or "/api/work-items/{id}/executions/{executionId}/complete"
                or "/api/work-items/{id}/executions/{executionId}/review/success"
                or "/api/work-items/{id}/executions/{executionId}/review/failure"
                or "/api/work-items/{id}/executions/{executionId}/review/decompose"
                or "/api/work-items/{id}/cancel"
                or "/api/work-items/{id}/dependencies"
                or "/api/work-items/{id}/verification-criteria"
                or "/api/work-items/{id}/decomposition";
            var isCallerAttributedPlanWrite = path == "/api/plans"
                || path.StartsWith("/api/plans/{id}/", StringComparison.Ordinal);
            var isCallerAttributedKnowledgeWrite = path is "/api/knowledge/imports"
                or "/api/knowledge/concepts"
                or "/api/knowledge/concepts/{id}"
                or "/api/knowledge/concepts/{id}/move";
            AssertUnsafeApiHeaders(
                paths,
                path,
                method,
                requiresIfMatch: path.Contains("{id}", StringComparison.Ordinal),
                requiresClientLabel: !isQueryOnlyPost
                    && !isCallerAttributedWorkItemWrite
                    && !isCallerAttributedPlanWrite
                    && !isCallerAttributedKnowledgeWrite);
        }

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

    private static string[] SuccessFields(string path, string method)
    {
        if (path == "/api/work-actors/{id}")
            return ["id", "kind", "displayName", "profileId", "isActive", "version"];
        if (path == "/api/work-items")
            return method == "get"
                ? ["page", "pageSize", "totalCount", "unfilteredTotalCount", "totalPages", "items"]
                : ["id"];
        if (path == "/api/work-items/{id}")
            return ["id", "parentId", "title", "description", "version", "status", "kind", "dependencies",
                "verificationCriteria", "createdAt", "updatedAt", "currentExecutionId", "attemptCount"];
        if (path == "/api/work-items/{id}/decomposition")
            return ["ids"];
        if (method == "get" && path is "/api/work-items/{id}/executions" or "/api/work-items/{id}/reviews")
            return ["items"];
        if (path.StartsWith("/api/work-items/", StringComparison.Ordinal))
            return ["id"];
        if (path == "/api/plans")
            return method == "get"
                ? ["page", "pageSize", "totalCount", "totalPages", "items"]
                : ["id"];
        if (path == "/api/plans/{id}")
            return ["id", "title", "body", "checklist", "status", "version", "revision", "agreedRevision",
                "agreedBy", "agreedAt", "createdAt", "updatedAt", "agreementAttribution"];
        if (path.StartsWith("/api/plans/", StringComparison.Ordinal))
            return ["id"];
        if (path == "/api/knowledge/imports")
            return ["importedDocuments", "updatedDocuments", "unchangedDocuments", "relationships",
                "unresolvedRelationships", "snapshot"];
        if (path == "/api/knowledge/documents")
            return ["items", "snapshot", "continuationToken"];
        if (path == "/api/knowledge/documents/by-reference")
            return ["id", "reference", "kind", "markdown", "metadata", "conceptType", "lifecycle", "revision",
                "contentHash", "createdAt", "updatedAt", "isComplete", "firstLine", "lastLine",
                "continuationToken", "indexingState"];
        if (path == "/api/knowledge/documents/by-reference/revisions")
            return ["items"];
        if (path == "/api/knowledge/search")
            return ["results", "page", "pageSize", "totalCount", "totalPages", "snapshot", "diagnostics",
                "continuationToken"];
        if (path is "/api/knowledge/relationships/query" or "/api/knowledge/relationships/history"
            or "/api/knowledge/relationships/shared-sources")
            return ["items", "snapshot", "isComplete", "continuationToken"];
        if (path == "/api/knowledge/relationships/source-impact")
            return ["sourceReference", "directEvidence", "downstreamCandidates", "maxDepth", "snapshot", "isComplete"];
        if (path == "/api/knowledge/relationships/path")
            return ["references", "edges", "maxDepth", "snapshot", "isComplete"];
        if (path.StartsWith("/api/knowledge/concepts", StringComparison.Ordinal))
            return ["id", "reference", "revision", "contentHash"];
        throw new InvalidOperationException($"No success response fields are defined for {method} {path}.");
    }

    private static void AssertResponseProperties(
        JsonElement root, JsonElement operation, string status, string[] expectedProperties)
    {
        var schema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        AssertSchemaProperties(root, schema, expectedProperties);
    }

    private static void AssertPlanAgreementAttributionSchema(JsonElement root, JsonElement operation, string status)
    {
        var responseSchema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        responseSchema = ResolveSchema(root, responseSchema);
        var attributionReference = responseSchema.GetProperty("properties").GetProperty("agreementAttribution");
        var attributionAlternatives = attributionReference.GetProperty("oneOf").EnumerateArray().ToArray();
        Assert.Equal(2, attributionAlternatives.Length);
        Assert.Equal("null", attributionAlternatives[0].GetProperty("type").GetString());
        Assert.Equal("#/components/schemas/CallerAttribution",
            attributionAlternatives[1].GetProperty("$ref").GetString());
        var attribution = ResolveSchema(root, attributionAlternatives[1]);
        AssertSchemaProperties(root, attribution, ["kind", "label", "source"]);

        var properties = attribution.GetProperty("properties");
        AssertStringEnum(root, properties.GetProperty("kind"), ["unknown", "human", "agent"]);
        AssertNullableString(properties.GetProperty("label"));
        AssertStringEnum(root, properties.GetProperty("source"), ["caller", "legacy"]);
        Assert.Equal(["kind", "label", "source"], attribution.GetProperty("required").EnumerateArray()
            .Select(property => property.GetString()!).Order(StringComparer.Ordinal));
    }

    private static void AssertReviewHistorySchema(JsonElement root, JsonElement operation, string status)
    {
        var responseSchema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        responseSchema = ResolveSchema(root, responseSchema);
        var reviewItems = responseSchema.GetProperty("properties").GetProperty("items")
            .GetProperty("items");
        var reviewSchema = ResolveSchema(root, reviewItems);
        var properties = reviewSchema.GetProperty("properties");

        AssertNullableSchema(root, properties.GetProperty("executorId"), "string");
        AssertNullableSchema(root, properties.GetProperty("reviewerId"), "string");
        AssertNullableSchema(root, properties.GetProperty("isSelfReview"), "boolean");
        var reviewAttribution = properties.GetProperty("reviewAttribution");
        AssertNullableSchema(root, reviewAttribution, "object");
        var callerAttribution = Assert.Single(reviewAttribution.GetProperty("oneOf").EnumerateArray(),
            alternative => alternative.TryGetProperty("$ref", out _));
        AssertCallerAttributionSchema(root, callerAttribution);
    }

    private static void AssertKnowledgeRevisionHistorySchema(JsonElement root, JsonElement operation, string status)
    {
        var responseSchema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        responseSchema = ResolveSchema(root, responseSchema);
        var revisionItems = responseSchema.GetProperty("properties").GetProperty("items")
            .GetProperty("items");
        var revisionSchema = ResolveSchema(root, revisionItems);
        AssertSchemaProperties(root, revisionSchema,
        [
            "revision", "reference", "contentHash", "actor", "changedAt", "operation", "attribution"
        ]);
        AssertCallerAttributionSchema(root, revisionSchema.GetProperty("properties").GetProperty("attribution"));
    }

    private static void AssertExecutionHistorySchema(JsonElement root, JsonElement operation, string status)
    {
        var responseSchema = operation.GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        responseSchema = ResolveSchema(root, responseSchema);
        var executionItems = responseSchema.GetProperty("properties").GetProperty("items")
            .GetProperty("items");
        var executionSchema = ResolveSchema(root, executionItems);
        AssertSchemaProperties(root, executionSchema,
        [
            "id", "workItemId", "executorId", "executorKind", "attemptNumber", "provider", "model",
            "version", "startedAt", "completedAt", "outcome", "summary", "startAttribution",
            "completionAttribution"
        ]);
        var properties = executionSchema.GetProperty("properties");
        AssertNullableSchema(root, properties.GetProperty("executorId"), "string");
        var executorKind = properties.GetProperty("executorKind");
        Assert.True(SchemaHasType(root, executorKind, "null"), executorKind.ToString());
        var executorKindReference = Assert.Single(executorKind.GetProperty("oneOf").EnumerateArray(),
            alternative => alternative.TryGetProperty("$ref", out _));
        var executorKindValues = ResolveSchema(root, executorKindReference).GetProperty("enum")
            .EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString()!).Order(StringComparer.Ordinal);
        Assert.Equal(["agent", "human"], executorKindValues);
        AssertNullableSchema(root, properties.GetProperty("completionAttribution"), "object");
        AssertCallerAttributionSchema(root, properties.GetProperty("startAttribution"));
        var completionAlternatives = properties.GetProperty("completionAttribution")
            .GetProperty("oneOf").EnumerateArray().ToArray();
        var completionAttribution = Assert.Single(completionAlternatives,
            alternative => alternative.TryGetProperty("$ref", out _));
        AssertCallerAttributionSchema(root, completionAttribution);
    }

    private static void AssertCallerAttributionSchema(JsonElement root, JsonElement schema)
    {
        schema = ResolveSchema(root, schema);
        AssertSchemaProperties(root, schema, ["kind", "label", "source"]);
        var properties = schema.GetProperty("properties");
        AssertStringEnum(root, properties.GetProperty("kind"), ["unknown", "human", "agent"]);
        AssertNullableString(properties.GetProperty("label"));
        AssertStringEnum(root, properties.GetProperty("source"), ["caller", "legacy"]);
        Assert.Equal(["kind", "label", "source"], schema.GetProperty("required").EnumerateArray()
            .Select(property => property.GetString()!).Order(StringComparer.Ordinal));
    }

    private static void AssertStringEnum(JsonElement root, JsonElement schema, string[] expectedValues)
    {
        schema = ResolveSchema(root, schema);
        Assert.True(SchemaHasType(root, schema, "string"), schema.ToString());
        Assert.True(schema.TryGetProperty("enum", out var values), schema.ToString());
        Assert.Equal(expectedValues.Order(StringComparer.Ordinal),
            values.EnumerateArray().Select(value => value.GetString()!).Order(StringComparer.Ordinal));
    }

    private static void AssertCallerAttributionRequestSchema(JsonElement root, JsonElement schema)
    {
        schema = ResolveSchema(root, schema);
        if (schema.TryGetProperty("oneOf", out var alternatives))
            schema = ResolveSchema(root, alternatives.EnumerateArray()
                .First(alternative => alternative.TryGetProperty("$ref", out _)));

        var properties = schema.GetProperty("properties");
        Assert.Equal(["kind", "label"], properties.EnumerateObject()
            .Select(property => property.Name).Order(StringComparer.Ordinal));
        AssertStringEnum(root, properties.GetProperty("kind"), ["human", "agent"]);
        Assert.Contains(
            "lowercase human or agent",
            properties.GetProperty("kind").GetProperty("description").GetString(),
            StringComparison.Ordinal);

        var label = ResolveSchema(root, properties.GetProperty("label"));
        Assert.True(SchemaHasType(root, label, "string"), label.ToString());
        Assert.False(SchemaHasType(root, label, "null"), label.ToString());
        Assert.Equal(
            @"[^\u0009-\u000D\u0020\u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]",
            label.GetProperty("pattern").GetString());
        Assert.Contains("nonblank", label.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("kind", schema.GetProperty("required").EnumerateArray()
            .Select(property => property.GetString()));
        Assert.DoesNotContain("label", schema.GetProperty("required").EnumerateArray()
            .Select(property => property.GetString()));
    }

    private static void AssertNullableString(JsonElement schema)
    {
        Assert.Equal(["null", "string"], schema.GetProperty("type").EnumerateArray()
            .Select(type => type.GetString()!).ToArray());
    }

    private static void AssertNullableSchema(JsonElement root, JsonElement schema, string type)
    {
        Assert.True(SchemaHasType(root, schema, type), schema.ToString());
        Assert.True(SchemaHasType(root, schema, "null"), schema.ToString());
    }

    private static void AssertRequestSchema(
        JsonElement root,
        JsonElement schema,
        (string Name, string Type, bool Required)[] expectedProperties,
        string operation)
    {
        if (schema.TryGetProperty("$ref", out var reference))
            schema = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(reference.GetString()!.Split('/').Last());
        if (expectedProperties.Length == 0)
        {
            Assert.Equal("object", schema.GetProperty("type").GetString());
            return;
        }
        var actualProperties = schema.GetProperty("properties");
        Assert.Equal(expectedProperties.Select(property => property.Name).Order(StringComparer.Ordinal),
            actualProperties.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        var requiredProperties = schema.TryGetProperty("required", out var required)
            ? required.EnumerateArray().Select(property => property.GetString()!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, type, isRequired) in expectedProperties)
        {
            var property = ResolveSchema(root, actualProperties.GetProperty(name));
            Assert.True(SchemaHasType(root, property, type),
                $"{operation} request property '{name}' does not have OpenAPI type '{type}'.");
            Assert.True(isRequired == requiredProperties.Contains(name),
                $"{operation} request property '{name}' has an incorrect required status.");
        }
    }

    private static bool SchemaHasType(JsonElement root, JsonElement schema, string expectedType)
    {
        schema = ResolveSchema(root, schema);
        if (schema.TryGetProperty("type", out var type))
            return type.ValueKind == JsonValueKind.Array
                ? type.EnumerateArray().Any(value => value.GetString() == expectedType)
                : type.GetString() == expectedType;
        if (schema.TryGetProperty("enum", out var values))
            return expectedType == "string" && values.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String);
        return schema.TryGetProperty("oneOf", out var alternatives)
            && alternatives.EnumerateArray().Any(alternative => SchemaHasType(root, alternative, expectedType));
    }

    private static JsonElement ResolveSchema(JsonElement root, JsonElement schema)
    {
        while (schema.TryGetProperty("$ref", out var reference))
            schema = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(reference.GetString()!.Split('/').Last());
        return schema;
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

    private static void AssertUnsafeApiHeaders(
        JsonElement paths,
        string path,
        string method,
        bool requiresIfMatch,
        bool requiresClientLabel = true)
    {
        var parameters = paths.GetProperty(path).GetProperty(method).GetProperty("parameters").EnumerateArray().ToArray();
        var clientLabels = parameters.Where(parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client"
            && parameter.GetProperty("in").GetString() == "header").ToArray();
        if (requiresClientLabel)
        {
            var clientLabel = Assert.Single(clientLabels);
            Assert.True(clientLabel.GetProperty("required").GetBoolean());
            Assert.Equal(
                new[] { "browser", "agent" },
                clientLabel.GetProperty("schema").GetProperty("enum").EnumerateArray()
                    .Select(value => value.GetString()).ToArray());
            Assert.Contains(
                "legacy audit attribution",
                clientLabel.GetProperty("description").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Empty(clientLabels);
        }

        var origin = Assert.Single(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "Origin"
            && parameter.GetProperty("in").GetString() == "header");
        Assert.True(origin.TryGetProperty("required", out var originRequired) && originRequired.GetBoolean());
        Assert.Equal(requiresIfMatch, parameters.Any(parameter =>
            parameter.GetProperty("name").GetString() == "If-Match"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean()));
    }
}
