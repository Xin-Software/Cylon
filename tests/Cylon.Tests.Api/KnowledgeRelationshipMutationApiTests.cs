using System.Net;
using System.Text;
using System.Text.Json;

namespace Cylon.Tests.Api;

public sealed class KnowledgeRelationshipMutationApiTests
{
    [Fact]
    public async Task AddAndRemoveRelationship_AdvanceSourceRevisionAndPreserveHistory()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var source = await CreateConceptAsync(client, "concept:api/relationship-source", "Source");
        var target = await CreateConceptAsync(client, "concept:api/relationship-target", "Target");

        using var addRequest = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"1\"");
        using var addResponse = await client.SendAsync(addRequest);

        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);
        Assert.Equal("\"2\"", addResponse.Headers.ETag?.Tag);
        using var addedEdge = await JsonDocument.ParseAsync(await addResponse.Content.ReadAsStreamAsync());
        var returnedEdge = addedEdge.RootElement;
        Assert.Equal(source.Reference, returnedEdge.GetProperty("fromReference").GetString());
        Assert.Equal(target.Reference, returnedEdge.GetProperty("toReference").GetString());
        Assert.Equal("supports", returnedEdge.GetProperty("relation").GetString());
        Assert.Equal(2, returnedEdge.GetProperty("evidenceRevision").GetInt32());
        var persistedEdge = Assert.Single(await GetRelationshipsAsync(client, source.Reference));
        Assert.Equal(returnedEdge.GetProperty("id").GetGuid(), persistedEdge.GetProperty("id").GetGuid());
        Assert.Equal(2, await GetRevisionAsync(client, source.Reference));
        Assert.Equal(1, await GetRevisionAsync(client, target.Reference));
        var revisionOperations = await GetRevisionOperationsAsync(client, source.Reference);
        Assert.Contains("relationship_added", revisionOperations);
        var history = await GetRelationshipHistoryAsync(client, source.Reference);
        Assert.Single(history);
        Assert.Equal("supports", history[0].GetProperty("relationship").GetProperty("relation").GetString());

        using var putRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/knowledge/concepts/{source.Id:D}")
        {
            Content = JsonContent(
                """{"markdown":"Updated body","title":"Updated source","description":"","type":"guidance","tags":[],"sources":[],"lifecycle":"stable","attribution":{"kind":"agent","label":"relationship tests"}}""")
        };
        putRequest.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        using var putResponse = await client.SendAsync(putRequest);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);

        var relationships = await GetRelationshipsAsync(client, source.Reference);
        Assert.Single(relationships);

        using var deleteRequest = RelationshipRequest(
            HttpMethod.Delete,
            RelationshipDeletePath(source.Id, target.Id, "supports"),
            AttributionBody(),
            "\"3\"");
        using var deleteResponse = await client.SendAsync(deleteRequest);

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        Assert.Equal("\"4\"", deleteResponse.Headers.ETag?.Tag);
        Assert.Equal(4, await GetRevisionAsync(client, source.Reference));
        Assert.Equal(1, await GetRevisionAsync(client, target.Reference));
        revisionOperations = await GetRevisionOperationsAsync(client, source.Reference);
        Assert.Contains("relationship_removed", revisionOperations);
        relationships = await GetRelationshipsAsync(client, source.Reference);
        Assert.Empty(relationships);
        history = await GetRelationshipHistoryAsync(client, source.Reference);
        Assert.Equal(2, history.Length);
    }

    [Fact]
    public async Task AddAndRemoveRelationship_RequireCurrentIfMatch()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var source = await CreateConceptAsync(client, "concept:api/relationship-preconditions", "Source");
        var target = await CreateConceptAsync(client, "concept:api/relationship-precondition-target", "Target");

        using var missingAdd = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"));
        using var missingAddResponse = await client.SendAsync(missingAdd);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingAddResponse.StatusCode);

        using var staleAdd = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"2\"");
        using var staleAddResponse = await client.SendAsync(staleAdd);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleAddResponse.StatusCode);
        Assert.Equal("stale_knowledge_revision", await GetProblemCodeAsync(staleAddResponse));

        using var add = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"1\"");
        using var addResponse = await client.SendAsync(add);
        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);

        using var missingDelete = RelationshipRequest(
            HttpMethod.Delete,
            RelationshipDeletePath(source.Id, target.Id, "supports"),
            AttributionBody());
        using var missingDeleteResponse = await client.SendAsync(missingDelete);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingDeleteResponse.StatusCode);

        using var staleDelete = RelationshipRequest(
            HttpMethod.Delete,
            RelationshipDeletePath(source.Id, target.Id, "supports"),
            AttributionBody(),
            "\"1\"");
        using var staleDeleteResponse = await client.SendAsync(staleDelete);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleDeleteResponse.StatusCode);
        Assert.Equal("stale_knowledge_revision", await GetProblemCodeAsync(staleDeleteResponse));
    }

    [Fact]
    public async Task RelationshipMutations_RejectInvalidMissingAndDuplicateEdges()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var source = await CreateConceptAsync(client, "concept:api/relationship-validation", "Source");
        var target = await CreateConceptAsync(client, "concept:api/relationship-validation-target", "Target");

        using var selfLink = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(source.Id, "supports"),
            "\"1\"");
        using var selfLinkResponse = await client.SendAsync(selfLink);
        Assert.Equal(HttpStatusCode.BadRequest, selfLinkResponse.StatusCode);
        Assert.Equal("invalid_knowledge_request", await GetProblemCodeAsync(selfLinkResponse));

        using var emptyRelation = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, " "),
            "\"1\"");
        using var emptyRelationResponse = await client.SendAsync(emptyRelation);
        Assert.Equal(HttpStatusCode.BadRequest, emptyRelationResponse.StatusCode);
        Assert.Equal("invalid_knowledge_request", await GetProblemCodeAsync(emptyRelationResponse));

        using var unknownSource = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{Guid.NewGuid():D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"1\"");
        using var unknownSourceResponse = await client.SendAsync(unknownSource);
        Assert.Equal(HttpStatusCode.NotFound, unknownSourceResponse.StatusCode);
        Assert.Equal("knowledge_not_found", await GetProblemCodeAsync(unknownSourceResponse));

        using var unknownTarget = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(Guid.NewGuid(), "supports"),
            "\"1\"");
        using var unknownTargetResponse = await client.SendAsync(unknownTarget);
        Assert.Equal(HttpStatusCode.NotFound, unknownTargetResponse.StatusCode);
        Assert.Equal("knowledge_not_found", await GetProblemCodeAsync(unknownTargetResponse));

        using var add = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"1\"");
        using var addResponse = await client.SendAsync(add);
        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);

        using var duplicate = RelationshipRequest(
            HttpMethod.Post,
            $"/api/knowledge/concepts/{source.Id:D}/relationships",
            RelationshipBody(target.Id, "supports"),
            "\"2\"");
        using var duplicateResponse = await client.SendAsync(duplicate);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        Assert.Equal("knowledge_conflict", await GetProblemCodeAsync(duplicateResponse));

        using var missingEdge = RelationshipRequest(
            HttpMethod.Delete,
            RelationshipDeletePath(source.Id, target.Id, "contradicts"),
            AttributionBody(),
            "\"2\"");
        using var missingEdgeResponse = await client.SendAsync(missingEdge);
        Assert.Equal(HttpStatusCode.NotFound, missingEdgeResponse.StatusCode);
        Assert.Equal("knowledge_not_found", await GetProblemCodeAsync(missingEdgeResponse));
    }

    [Fact]
    public async Task RelationshipMutationRoutes_ExposeConditionalBodiesAndETags()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        var paths = root.GetProperty("paths");
        var add = paths.GetProperty("/api/knowledge/concepts/{id}/relationships").GetProperty("post");
        var remove = paths.GetProperty("/api/knowledge/concepts/{id}/relationships").GetProperty("delete");

        Assert.Equal("Created", add.GetProperty("responses").GetProperty("201").GetProperty("description").GetString());
        Assert.Equal("No Content", remove.GetProperty("responses").GetProperty("204").GetProperty("description").GetString());
        Assert.True(add.GetProperty("responses").GetProperty("201").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.True(remove.GetProperty("responses").GetProperty("204").GetProperty("headers").TryGetProperty("ETag", out _));
        var addResponseSchema = add.GetProperty("responses").GetProperty("201").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        Assert.Equal(
            "KnowledgeRelationshipReadModel",
            addResponseSchema.GetProperty("$ref").GetString()!.Split('/').Last());

        foreach (var operation in new[] { add, remove })
            Assert.Contains(operation.GetProperty("parameters").EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "If-Match"
                && parameter.GetProperty("required").GetBoolean());

        var addSchema = GetRequestSchema(root, add);
        Assert.Equal(
            ["attribution", "relation", "targetId"],
            addSchema.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()).Order(StringComparer.Ordinal));

        var removeSchema = GetRequestSchema(root, remove);
        Assert.Equal(
            ["attribution"],
            removeSchema.GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()));
        var removeParameters = remove.GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString())
            .ToArray();
        Assert.Contains("targetId", removeParameters);
        Assert.Contains("relation", removeParameters);
    }

    private static async Task<(Guid Id, string Reference)> CreateConceptAsync(
        HttpClient client,
        string reference,
        string title)
    {
        var body = JsonSerializer.Serialize(new
        {
            reference,
            markdown = $"# {title}",
            title,
            description = "",
            type = "guidance",
            attribution = new { kind = "agent", label = "relationship tests" }
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/concepts")
        {
            Content = JsonContent(body)
        };
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return (json.RootElement.GetProperty("id").GetGuid(), reference);
    }

    private static async Task<JsonElement[]> GetRelationshipsAsync(HttpClient client, string reference)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/knowledge/relationships/query")
        {
            Content = JsonContent(JsonSerializer.Serialize(new
            {
                reference,
                direction = "outgoing"
            }))
        };
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(edge => edge.Clone())
            .ToArray();
    }

    private static async Task<JsonElement[]> GetRelationshipHistoryAsync(HttpClient client, string reference)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/knowledge/relationships/history")
        {
            Content = JsonContent(JsonSerializer.Serialize(new
            {
                reference,
                direction = "outgoing"
            }))
        };
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.Clone())
            .ToArray();
    }

    private static async Task<int> GetRevisionAsync(HttpClient client, string reference)
    {
        using var response = await client.GetAsync(
            $"/api/knowledge/documents/by-reference?reference={Uri.EscapeDataString(reference)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("revision").GetInt32();
    }

    private static async Task<string[]> GetRevisionOperationsAsync(HttpClient client, string reference)
    {
        using var response = await client.GetAsync(
            $"/api/knowledge/documents/by-reference/revisions?reference={Uri.EscapeDataString(reference)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(revision => revision.GetProperty("operation").GetString()!)
            .ToArray();
    }

    private static async Task<string?> GetProblemCodeAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    private static JsonElement GetRequestSchema(JsonElement root, JsonElement operation)
    {
        var schemaName = operation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!
            .Split('/').Last();
        return root.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
    }

    private static HttpRequestMessage RelationshipRequest(
        HttpMethod method,
        string path,
        string body,
        string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent(body)
        };
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static string RelationshipBody(Guid targetId, string relation) =>
        JsonSerializer.Serialize(new
        {
            targetId,
            relation,
            attribution = new { kind = "agent", label = "relationship tests" }
        });

    private static string AttributionBody() =>
        """{"attribution":{"kind":"agent","label":"relationship tests"}}""";

    private static string RelationshipDeletePath(Guid sourceId, Guid targetId, string relation) =>
        $"/api/knowledge/concepts/{sourceId:D}/relationships?targetId={targetId:D}&relation={Uri.EscapeDataString(relation)}";

    private static StringContent JsonContent(string body) =>
        new(body, Encoding.UTF8, "application/json");
}
