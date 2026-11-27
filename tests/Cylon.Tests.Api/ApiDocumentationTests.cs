using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cylon.Tests.Api;

public sealed class ApiDocumentationTests
{
    [Fact]
    public async Task OpenApi_CreateWorkItemPlanId_IsOptionalNullableUuid()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("CreateWorkItemRequest");
        var planId = schema.GetProperty("properties").GetProperty("planId");

        Assert.Equal("uuid", planId.GetProperty("format").GetString());
        Assert.Equal(new[] { "null", "string" },
            planId.GetProperty("type").EnumerateArray().Select(type => type.GetString()).Order());
        Assert.DoesNotContain(schema.GetProperty("required").EnumerateArray(),
            property => property.GetString() == "planId");
    }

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
        Assert.DoesNotContain(paths.EnumerateObject(), path =>
            path.Name.StartsWith("/api/knowledge/imports", StringComparison.Ordinal)
            || path.Name.StartsWith("/api/knowledge/exports", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenApi_DescribesEveryBusinessOperationAndExcludesInternalRoutes()
    {
        using var factory = new ApiFactory(environment: "Production", controlToken: "test-token", hostMode: true);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var expectedOperations = new (string Path, string Method, string Success)[]
        {
            ("/api/telemetry/traces", "get", "200"),
            ("/api/telemetry/traces", "delete", "204"),
            ("/api/telemetry/traces/{traceId}/spans", "get", "200"),
            ("/api/workspaces/main", "get", "200"),
            ("/api/workspaces", "get", "200"),
            ("/api/workspaces", "post", "200"),
            ("/api/projects", "get", "200"),
            ("/api/projects", "post", "200"),
            ("/api/projects/checkouts", "get", "200"),
            ("/api/projects/register-checkout", "post", "200"),
            ("/api/projects/{id}", "delete", "204"),
            ("/api/projects/{id}/checkouts", "get", "200"),
            ("/api/projects/{id}/checkouts", "post", "200"),
            ("/api/projects/{id}/checkouts", "put", "200"),
            ("/api/projects/{id}/name", "put", "200"),
            ("/api/work-items", "get", "200"),
            ("/api/work-items", "post", "201"),
            ("/api/work-items/changes", "get", "200"),
            ("/api/work-items/{id}", "get", "200"),
            ("/api/work-items/{id}/ready", "post", "200"),
            ("/api/work-items/{id}/block-routing", "post", "200"),
            ("/api/work-items/{id}/unblock", "post", "200"),
            ("/api/work-items/{id}/executions", "get", "200"),
            ("/api/work-items/{id}/executions", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/complete", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/model-mismatch/recover", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/model", "put", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/success", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/failure", "post", "200"),
            ("/api/work-items/{id}/executions/{executionId}/review/decompose", "post", "200"),
            ("/api/work-items/{id}/reviews", "get", "200"),
            ("/api/work-items/{id}/cancel", "post", "200"),
            ("/api/work-items/{id}/dependencies", "put", "200"),
            ("/api/work-items/{id}/difficulty", "put", "200"),
            ("/api/work-items/{id}/handoff", "get", "200"),
            ("/api/work-items/{id}/retrospective-eligibility", "get", "200"),
            ("/api/work-items/{id}/retrospective", "get", "200"),
            ("/api/work-items/{id}/retrospective/start", "post", "200"),
            ("/api/work-items/{id}/retrospective/complete", "post", "200"),
            ("/api/work-items/{id}/retrospective/fail", "post", "200"),
            ("/api/work-items/{id}/verification-criteria", "put", "200"),
            ("/api/work-items/{id}/decomposition", "post", "200"),
            ("/api/work-actors/humans", "post", "410"),
            ("/api/work-actors/{id}", "get", "200"),
            ("/api/work-actors/browser", "get", "410"),
            ("/api/work-actors/browser", "put", "410"),
            ("/api/settings/model-routing", "get", "200"),
            ("/api/settings/model-routing", "put", "200"),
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
            ("/api/knowledge/sync", "post", "200"),
            ("/api/knowledge/sync/complete", "post", "204"),
            ("/api/knowledge/sync/resolve", "post", "200"),
            ("/api/knowledge/reviews/queue", "get", "200"),
            ("/api/knowledge/concepts/{id}/reviews", "post", "200"),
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
            ("/api/knowledge/concepts/{id}/move", "post", "200"),
            ("/api/knowledge/concepts/{id}/relationships", "post", "201"),
            ("/api/knowledge/concepts/{id}/relationships", "delete", "204")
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
            if (path == "/api/work-items/changes")
            {
                var content = operation.GetProperty("responses").GetProperty("200").GetProperty("content");
                Assert.True(
                    content.TryGetProperty("text/event-stream", out var eventStream),
                    "GET /api/work-items/changes must document text/event-stream.");
                AssertSchemaProperties(root, eventStream.GetProperty("schema"), ["id", "version"]);
                Assert.Contains("work-item-reset", description.GetString(), StringComparison.Ordinal);
            }
            else if (successStatus == "410")
                AssertProblemSchema(operation, "410");
            else if (successStatus == "204")
                Assert.False(operation.GetProperty("responses").GetProperty("204").TryGetProperty("content", out _));
            else
                AssertResponseProperties(root, operation, successStatus, SuccessFields(path, method));
            AssertProblemSchema(operation, "400");
            AssertProblemSchema(operation, "500");
            if (path == "/api/workspaces/main")
            {
                AssertProblemSchema(operation, "404");
                AssertProblemSchema(operation, "409");
            }
            AssertPathParameters(operation, path);
        }

        var bodyProperties = new (string Path, string Method, (string Name, string Type, bool Required)[] Properties)[]
        {
            ("/api/workspaces", "post", [("branch", "string", true), ("attribution", "object", true)]),
            ("/api/projects/register-checkout", "post", [("name", "string", true), ("commonDirectory", "string", true), ("attribution", "object", true)]),
            ("/api/projects/{id}", "delete", [("attribution", "object", true)]),
            ("/api/knowledge/sync", "post", [("events", "array", true), ("attribution", "object", true)]),
            ("/api/knowledge/sync/complete", "post", [("snapshot", "string", true), ("sources", "array", true), ("attribution", "object", true)]),
            ("/api/knowledge/sync/resolve", "post", [("chosenLeaf", "string", true), ("attribution", "object", true)]),
            ("/api/work-items", "post", [("title", "string", true), ("description", "string", true), ("kind", "string", true), ("attribution", "object", true), ("planId", "string", false), ("difficulty", "string", false)]),
            ("/api/work-items/{id}/ready", "post", [("attribution", "object", true)]),
            ("/api/work-items/{id}/retrospective/start", "post", [("attribution", "object", true)]),
            ("/api/work-items/{id}/retrospective/complete", "post", [("criteria", "array", true), ("missingEvidence", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/retrospective/fail", "post", [("attribution", "object", true)]),
            ("/api/work-items/{id}/cancel", "post", [("reason", "string", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/dependencies", "put", [("dependencies", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/difficulty", "put", [("difficulty", "string", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/verification-criteria", "put", [("verificationCriteria", "array", true), ("attribution", "object", true)]),
            ("/api/work-items/{id}/decomposition", "post", [("children", "array", true), ("attribution", "object", true)]),
            ("/api/settings/model-routing", "put", [("low", "string", true), ("medium", "string", true),
                ("high", "string", true), ("veryHigh", "string", true), ("strictModelEnforcement", "boolean", true),
                ("attribution", "object", true)]),
            ("/api/plans", "post", [("title", "string", true), ("body", "string", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/title", "put", [("title", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/body", "put", [("body", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist", "post", [("text", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}", "put", [("text", "string", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}", "delete", [("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/order", "put", [("itemIds", "array", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/checklist/{itemId}/checked", "put", [("isChecked", "boolean", true), ("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/agreement", "post", [("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/withdrawal", "post", [("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/close", "post", [("expectedRevision", "integer", true), ("attribution", "object", true)]),
            ("/api/plans/{id}/abandon", "post", [("expectedRevision", "integer", true), ("attribution", "object", true)]),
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
                ("reference", "string", true), ("markdown", "string", true), ("title", "string", true),
                ("description", "string", true), ("type", "string", true), ("tags", "array", true),
                ("sources", "array", true), ("relationships", "array", false), ("lifecycle", "string", false),
                ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}", "put", [
                ("markdown", "string", true), ("title", "string", true), ("description", "string", true),
                ("type", "string", true), ("tags", "array", true), ("sources", "array", true),
                ("lifecycle", "string", true), ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}/move", "post", [("newReference", "string", true), ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}/relationships", "post", [
                ("targetId", "string", true), ("relation", "string", true), ("attribution", "object", true)]),
            ("/api/knowledge/concepts/{id}/relationships", "delete", [("attribution", "object", true)])
        };

        foreach (var (path, method, properties) in bodyProperties)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            var requestBody = operation.GetProperty("requestBody");
            Assert.True(requestBody.GetProperty("required").GetBoolean(), $"{method} {path} must require its JSON body.");
            AssertRequestSchema(root, requestBody.GetProperty("content").GetProperty("application/json")
                .GetProperty("schema"), properties, $"{method} {path}");
        }
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents").GetProperty("get"),
            ("pathPrefix", "string", false), ("sourcePath", "string", false), ("tag", "string", false),
            ("pageSize", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference").GetProperty("get"),
            ("reference", "string", true), ("revision", "integer", false), ("firstLine", "integer", false),
            ("lastLine", "integer", false), ("continuationToken", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/documents/by-reference/revisions").GetProperty("get"),
            ("reference", "string", true));
        AssertQueryParameters(paths.GetProperty("/api/knowledge/concepts/{id}/relationships").GetProperty("delete"),
            ("targetId", "string", true), ("relation", "string", true));
        AssertQueryParameters(paths.GetProperty("/api/work-items").GetProperty("get"),
            ("page", "integer", false), ("pageSize", "integer", false), ("status", "string", false),
            ("kind", "string", false), ("parentId", "string", false));
        AssertQueryParameters(paths.GetProperty("/api/plans").GetProperty("get"),
            ("page", "integer", false), ("pageSize", "integer", false), ("status", "string", false));

        var purgeTraces = paths.GetProperty("/api/telemetry/traces").GetProperty("delete");
        AssertProblemSchema(purgeTraces, "415");
        AssertProblemSchema(purgeTraces, "503");
        AssertMutationHeaders(paths, "/api/telemetry/traces", "delete", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/workspaces", "post", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/knowledge/sync/complete", "post", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/projects", "post", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/projects/{id}/name", "put", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/projects/register-checkout", "post", requiresIfMatch: false);
        AssertMutationHeaders(paths, "/api/projects/{id}", "delete", requiresIfMatch: false);
        AssertProblemSchema(paths.GetProperty("/api/projects/register-checkout").GetProperty("post"), "409");
        AssertProblemSchema(paths.GetProperty("/api/projects/register-checkout").GetProperty("post"), "415");
        AssertProblemSchema(paths.GetProperty("/api/projects/{id}").GetProperty("delete"), "404");
        AssertProblemSchema(paths.GetProperty("/api/projects/{id}").GetProperty("delete"), "415");
        AssertMutationHeaders(paths, "/api/work-items", "post", requiresIfMatch: false);
        foreach (var action in new[] { "start", "complete", "fail" })
            AssertMutationHeaders(paths, $"/api/work-items/{{id}}/retrospective/{action}", "post", requiresIfMatch: false);
        AssertResponseHeader(paths.GetProperty("/api/work-items/{id}/handoff").GetProperty("get"), "200", "ETag");
        AssertMutationHeaders(paths, "/api/settings/model-routing", "put", requiresIfMatch: true);
        foreach (var (path, method) in new[]
        {
            ("/api/work-items/{id}/ready", "post"),
            ("/api/work-items/{id}/block-routing", "post"),
            ("/api/work-items/{id}/unblock", "post"),
            ("/api/work-items/{id}/executions", "post"),
            ("/api/work-items/{id}/executions/{executionId}/complete", "post"),
            ("/api/work-items/{id}/executions/{executionId}/model-mismatch/recover", "post"),
            ("/api/work-items/{id}/executions/{executionId}/model", "put"),
            ("/api/work-items/{id}/executions/{executionId}/review/success", "post"),
            ("/api/work-items/{id}/executions/{executionId}/review/failure", "post"),
            ("/api/work-items/{id}/executions/{executionId}/review/decompose", "post"),
            ("/api/work-items/{id}/cancel", "post"),
            ("/api/work-items/{id}/dependencies", "put"),
            ("/api/work-items/{id}/difficulty", "put"),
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
            ("/api/knowledge/search", "post"),
            ("/api/knowledge/relationships/query", "post"),
            ("/api/knowledge/relationships/history", "post"),
            ("/api/knowledge/relationships/source-impact", "post"),
            ("/api/knowledge/relationships/path", "post"),
            ("/api/knowledge/relationships/shared-sources", "post"),
            ("/api/knowledge/concepts", "post"),
            ("/api/knowledge/concepts/{id}", "put"),
            ("/api/knowledge/concepts/{id}/move", "post"),
            ("/api/knowledge/concepts/{id}/relationships", "post"),
            ("/api/knowledge/concepts/{id}/relationships", "delete")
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
        var addRelationship = paths.GetProperty("/api/knowledge/concepts/{id}/relationships").GetProperty("post");
        var removeRelationship = paths.GetProperty("/api/knowledge/concepts/{id}/relationships").GetProperty("delete");
        foreach (var operation in new[] { addRelationship, removeRelationship })
            foreach (var status in new[] { "404", "409", "412", "415", "428" })
                AssertProblemSchema(operation, status);
        AssertResponseHeader(addRelationship, "201", "ETag");
        AssertResponseHeader(removeRelationship, "204", "ETag");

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
        if (path.StartsWith("/api/telemetry/traces", StringComparison.Ordinal))
            return ["items", "nextCursor"];
        if (path == "/api/projects")
            return method == "get" ? ["items"] : ["id", "name", "slug"];
        if (path == "/api/projects/{id}/checkouts" && method == "get") return ["items"];
        if (path is "/api/projects/checkouts" or "/api/projects/{id}/checkouts")
            return ["projectId", "commonDirectory"];
        if (path is "/api/projects/{id}/name" or "/api/projects/register-checkout")
            return ["id", "name", "slug"];
        if (path == "/api/workspaces/main")
            return ["id"];
        if (path == "/api/workspaces")
            return method == "get" ? ["items"] : ["id", "branch", "lastSynchronizedAt"];
        if (path == "/api/work-actors/humans")
            return ["id"];
        if (path == "/api/work-actors/browser")
            return ["browserActorId", "effectiveActorId", "restartRequired"];
        if (path == "/api/work-actors/{id}")
            return ["id", "kind", "displayName", "profileId", "isActive", "version"];
        if (path == "/api/work-items")
            return method == "get"
                ? ["page", "pageSize", "totalCount", "unfilteredTotalCount", "totalPages", "items"]
                : ["id"];
        if (path == "/api/work-items/{id}")
            return ["id", "parentId", "title", "description", "version", "status", "kind", "dependencies",
                "verificationCriteria", "createdAt", "updatedAt", "currentExecutionId", "attemptCount", "planId", "difficulty"];
        if (path == "/api/work-items/{id}/handoff")
            return ["model", "routingVersion", "strictModelEnforcement"];
        if (path == "/api/work-items/{id}/retrospective-eligibility")
            return ["selected", "reasons"];
        if (path.Contains("/retrospective", StringComparison.Ordinal))
            return ["workItemId", "status", "startedAt", "endedAt", "selectionReasons", "report", "startAttribution", "endAttribution"];
        if (path == "/api/work-items/{id}/decomposition")
            return ["ids"];
        if (method == "get" && path is "/api/work-items/{id}/executions" or "/api/work-items/{id}/reviews")
            return ["items"];
        if (path.StartsWith("/api/work-items/", StringComparison.Ordinal))
            return ["id"];
        if (path == "/api/settings/model-routing")
            return ["low", "medium", "high", "veryHigh", "strictModelEnforcement"];
        if (path == "/api/plans")
            return method == "get"
                ? ["page", "pageSize", "totalCount", "totalPages", "items"]
                : ["id"];
        if (path == "/api/plans/{id}")
            return ["id", "title", "body", "checklist", "status", "version", "revision", "agreedRevision",
                "agreedBy", "agreementAttribution", "agreedAt", "createdAt", "updatedAt"];
        if (path.StartsWith("/api/plans/", StringComparison.Ordinal))
            return ["id"];
        if (path is "/api/knowledge/sync" or "/api/knowledge/sync/resolve")
            return ["events", "conflicts", "sourcePaths", "snapshot"];
        if (path == "/api/knowledge/reviews/queue")
            return ["items", "snapshot", "continuationToken"];
        if (path == "/api/knowledge/concepts/{id}/reviews")
            return ["id", "documentId", "reference", "reviewedRevision", "reviewedAt", "outcome", "summary", "findings", "attribution"];
        if (path == "/api/knowledge/documents")
            return ["items", "snapshot", "continuationToken"];
        if (path == "/api/knowledge/documents/by-reference")
            return ["id", "reference", "kind", "markdown", "title", "description", "tags", "sources", "type", "lifecycle", "revision",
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
        if (path == "/api/knowledge/concepts/{id}/relationships" && method == "post")
            return ["id", "fromReference", "toReference", "relation", "origin", "evidenceReference",
                "evidenceRevision", "evidenceLocation", "context", "anchor", "originalTarget", "isResolved"];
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
            return expectedType == "string" && values.EnumerateArray().All(value => value.ValueKind is JsonValueKind.String or JsonValueKind.Null);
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
        var parameters = operation.GetProperty("parameters").EnumerateArray()
            .Where(parameter => parameter.GetProperty("in").GetString() == "query")
            .ToArray();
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
        Assert.DoesNotContain(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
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
