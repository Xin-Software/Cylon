using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cylon.Tests.Api;

public sealed class KnowledgeApiTests
{
    [Fact]
    public async Task ImportBrowseAndRead_ExposeOriginalKnowledgeAndCompleteness()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var import = await ImportAsync(client);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        using var importJson = await JsonDocument.ParseAsync(await import.Content.ReadAsStreamAsync());
        var imported = importJson.RootElement.GetProperty("outcome").GetProperty("importedDocuments").GetInt32();
        Assert.True(imported > 0);

        using var read = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Adomain%2Fwork-item-versioning");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var document = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.True(document.RootElement.GetProperty("isComplete").GetBoolean());
        Assert.Contains("The version changes once per unit of work.",
            document.RootElement.GetProperty("markdown").GetString());
        Assert.Equal("concept:domain/work-item-versioning",
            document.RootElement.GetProperty("reference").GetString());

        using var range = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Adomain%2Fwork-item-versioning&firstLine=1&lastLine=2");
        Assert.Equal(HttpStatusCode.OK, range.StatusCode);
        using var rangeJson = await JsonDocument.ParseAsync(await range.Content.ReadAsStreamAsync());
        var rangeContinuation = rangeJson.RootElement.GetProperty("continuationToken").GetString();
        Assert.NotNull(rangeContinuation);
        using var nextRange = await client.GetAsync(
            $"/api/knowledge/documents/by-reference?reference=concept%3Adomain%2Fwork-item-versioning&continuationToken={Uri.EscapeDataString(rangeContinuation!)}");
        Assert.Equal(HttpStatusCode.OK, nextRange.StatusCode);
        using var nextRangeJson = await JsonDocument.ParseAsync(await nextRange.Content.ReadAsStreamAsync());
        Assert.Equal(3, nextRangeJson.RootElement.GetProperty("firstLine").GetInt32());
        Assert.Equal(1, nextRangeJson.RootElement.GetProperty("revision").GetInt32());

        using var firstPage = await client.GetAsync("/api/knowledge/documents?pageSize=1");
        using var firstJson = await JsonDocument.ParseAsync(await firstPage.Content.ReadAsStreamAsync());
        var continuation = firstJson.RootElement.GetProperty("continuationToken").GetString();
        Assert.NotNull(continuation);
        using var secondPage = await client.GetAsync(
            $"/api/knowledge/documents?pageSize=1&continuationToken={Uri.EscapeDataString(continuation!)}");
        using var secondJson = await JsonDocument.ParseAsync(await secondPage.Content.ReadAsStreamAsync());
        Assert.NotEqual(
            firstJson.RootElement.GetProperty("items")[0].GetProperty("reference").GetString(),
            secondJson.RootElement.GetProperty("items")[0].GetProperty("reference").GetString());
    }

    [Fact]
    public async Task ImportEndpoint_RejectsMissingMutationIdentity()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/imports")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchAndRelationshipEndpoints_ReturnEvidenceWithoutModelInference()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var import = await ImportAsync(client);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);

        using var searchRequest = AgentPost(
            "/api/knowledge/search",
            """{"text":"_baseVersion","mode":"literal","pageSize":10}""");
        using var search = await client.SendAsync(searchRequest);
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        using var searchJson = await JsonDocument.ParseAsync(await search.Content.ReadAsStreamAsync());
        var result = Assert.Single(searchJson.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("concept:domain/work-item-versioning", result.GetProperty("reference").GetString());
        Assert.Equal("literal", result.GetProperty("mode").GetString());

        using var relationshipsRequest = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:domain/work-item-versioning","direction":"outgoing","relation":"derived_from"}""");
        using var relationships = await client.SendAsync(relationshipsRequest);
        Assert.Equal(HttpStatusCode.OK, relationships.StatusCode);
        using var relationshipsJson = await JsonDocument.ParseAsync(await relationships.Content.ReadAsStreamAsync());
        Assert.Contains(
            relationshipsJson.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("toReference").GetString()
                == "source:src/Cylon.Domain/WorkItems/WorkItem.cs");

        using var pathRequest = AgentPost(
            "/api/knowledge/relationships/path",
            """{"fromReference":"concept:domain/work-item-versioning","toReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","relation":"derived_from"}""");
        using var path = await client.SendAsync(pathRequest);
        Assert.Equal(HttpStatusCode.OK, path.StatusCode);

        using var sharedSourcesRequest = AgentPost(
            "/api/knowledge/relationships/shared-sources",
            """{"reference":"concept:domain/work-item-versioning","pageSize":10}""");
        using var sharedSources = await client.SendAsync(sharedSourcesRequest);
        Assert.Equal(HttpStatusCode.OK, sharedSources.StatusCode);

        using var relationshipHistoryRequest = AgentPost(
            "/api/knowledge/relationships/history",
            """{"reference":"concept:domain/work-item-versioning","direction":"both","pageSize":10}""");
        using var relationshipHistory = await client.SendAsync(relationshipHistoryRequest);
        Assert.Equal(HttpStatusCode.OK, relationshipHistory.StatusCode);

        using var sourceImpactRequest = AgentPost(
            "/api/knowledge/relationships/source-impact",
            """{"sourceReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","maxDepth":0}""");
        using var sourceImpact = await client.SendAsync(sourceImpactRequest);
        Assert.Equal(HttpStatusCode.OK, sourceImpact.StatusCode);
        using var sourceImpactJson = await JsonDocument.ParseAsync(await sourceImpact.Content.ReadAsStreamAsync());
        Assert.Contains(
            sourceImpactJson.RootElement.GetProperty("directEvidence").EnumerateArray(),
            edge => edge.GetProperty("fromReference").GetString() == "concept:domain/work-item-versioning");

        using var historicalRead = await client.GetAsync(
            "/api/knowledge/documents/by-reference/revisions?reference=concept%3Adomain%2Fwork-item-versioning");
        Assert.Equal(HttpStatusCode.OK, historicalRead.StatusCode);
    }

    [Fact]
    public async Task ConceptWriteEndpoints_RequireRevisionsAndKeepOldReferencesReadable()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var createRequest = AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Original","metadata":{"customField":"keep","verified":true},"conceptType":"guidance","lifecycle":"stable"}""");
        using var created = await client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"1\"", created.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var duplicateRequest = AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Duplicate","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""");
        using var duplicate = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var updateRequest = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Updated","metadata":{"title":"Updated"},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updated = await client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);

        using var moveRequest = AgentPost(
            $"/api/knowledge/concepts/{id:D}/move",
            """{"newReference":"concept:api/renamed-flow"}""");
        moveRequest.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        using var moved = await client.SendAsync(moveRequest);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("\"3\"", moved.Headers.ETag?.Tag);

        using var oldReference = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fwrite-flow");
        Assert.Equal(HttpStatusCode.OK, oldReference.StatusCode);
        using var oldJson = await JsonDocument.ParseAsync(await oldReference.Content.ReadAsStreamAsync());
        Assert.Equal("concept:api/renamed-flow", oldJson.RootElement.GetProperty("reference").GetString());
        Assert.False(oldJson.RootElement.GetProperty("metadata").TryGetProperty("verified", out _));

        using var staleRequest = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Stale","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"2\"");
        using var stale = await client.SendAsync(staleRequest);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task ConcurrentConceptUpdates_RejectOneStaleRevision()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var createRequest = AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/concurrent-flow","markdown":"# Original","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""");
        using var created = await client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var firstRequest = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# First","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var secondRequest = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Second","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        var updates = await Task.WhenAll(client.SendAsync(firstRequest), client.SendAsync(secondRequest));
        var responses = await Task.WhenAll(updates.Select(async response =>
            (response.StatusCode, Body: await response.Content.ReadAsStringAsync())));

        Assert.Single(updates, response => response.StatusCode == HttpStatusCode.OK);
        Assert.True(
            updates.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed) == 1,
            string.Join(Environment.NewLine, responses.Select(response => $"{response.StatusCode}: {response.Body}")));
        foreach (var response in updates)
            response.Dispose();
    }

    private static async Task<HttpResponseMessage> ImportAsync(HttpClient client)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "knowledge"));
        var id = Guid.NewGuid();
        var documents = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Select(path => new { path = Path.GetRelativePath(root, path).Replace('\\', '/'), content = File.ReadAllText(path) })
            .ToArray();
        using var request = AgentPost("/api/knowledge/imports",
            JsonSerializer.Serialize(new
            {
                submissionId = id,
                bundleRoot = "knowledge",
                documents,
                attribution = new { kind = "agent", label = "knowledge API tests" }
            }));
        using var preview = await client.SendAsync(request);
        Assert.True(preview.StatusCode == HttpStatusCode.Created,
            $"{preview.StatusCode}: {await preview.Content.ReadAsStringAsync()}");
        using var apply = AgentPost($"/api/knowledge/imports/{id:D}/apply",
            """{"attribution":{"kind":"agent","label":"knowledge API tests"}}""");
        return await client.SendAsync(apply);
    }

    private static string AddAttribution(string body)
    {
        var root = JsonNode.Parse(body)!.AsObject();
        root["attribution"] ??= JsonSerializer.SerializeToNode(new { kind = "agent", label = "knowledge API tests" });
        return root.ToJsonString();
    }

    private static HttpRequestMessage AgentPost(string path, string body)
    {
        if (path == "/api/knowledge/imports" || path.StartsWith("/api/knowledge/concepts", StringComparison.Ordinal))
            body = AddAttribution(body);
        return new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private static HttpRequestMessage AgentPut(string path, string body, string ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Content = new StringContent(AddAttribution(body), Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }
}
