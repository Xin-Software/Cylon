using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cylon.Tests.Api;

public sealed class KnowledgeApiTests
{
    [Fact]
    public async Task ConceptCreateBrowseAndRead_ExposeOriginalContentAndCompleteness()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/browse","markdown":"# Browse\nThe version changes once per unit of work.","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""");

        using var created = await client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"1\"", created.Headers.ETag?.Tag);

        using var read = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var document = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.True(document.RootElement.GetProperty("isComplete").GetBoolean());
        Assert.Contains("The version changes once per unit of work.",
            document.RootElement.GetProperty("markdown").GetString());
        Assert.Equal("concept:api/browse", document.RootElement.GetProperty("reference").GetString());

        using var range = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse&firstLine=1&lastLine=1");
        Assert.Equal(HttpStatusCode.OK, range.StatusCode);
        using var rangeJson = await JsonDocument.ParseAsync(await range.Content.ReadAsStreamAsync());
        var continuation = rangeJson.RootElement.GetProperty("continuationToken").GetString();
        Assert.NotNull(continuation);
        using var nextRange = await client.GetAsync(
            $"/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse&continuationToken={Uri.EscapeDataString(continuation!)}");
        Assert.Equal(HttpStatusCode.OK, nextRange.StatusCode);
        using var nextRangeJson = await JsonDocument.ParseAsync(await nextRange.Content.ReadAsStreamAsync());
        Assert.Equal(2, nextRangeJson.RootElement.GetProperty("firstLine").GetInt32());
        Assert.Equal(1, nextRangeJson.RootElement.GetProperty("revision").GetInt32());

        using var list = await client.GetAsync("/api/knowledge/documents?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal("concept:api/browse",
            Assert.Single(listJson.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("reference").GetString());
    }

    [Fact]
    public async Task ConceptWrites_DoNotProjectMarkdownLinksFootnotesOrNestedPaths()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:nested/no-edges","markdown":"# No edges\n[Target](../../../src/nested/Target.cs)\n\n[^source]\n\n[^source]: ../../../src/nested/Source.cs","metadata":{},"conceptType":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var firstQuery = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:nested/no-edges","direction":"outgoing"}""");
        using var firstRelationships = await client.SendAsync(firstQuery);
        Assert.Equal(HttpStatusCode.OK, firstRelationships.StatusCode);
        using var firstJson = await JsonDocument.ParseAsync(await firstRelationships.Content.ReadAsStreamAsync());
        Assert.Empty(firstJson.RootElement.GetProperty("items").EnumerateArray());

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Updated\n[Other](../../nested/Other.md)\n\n[^note]\n\n[^note]: ../../src/Other.cs","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updated = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        using var secondQuery = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:nested/no-edges","direction":"outgoing"}""");
        using var secondRelationships = await client.SendAsync(secondQuery);
        Assert.Equal(HttpStatusCode.OK, secondRelationships.StatusCode);
        using var secondJson = await JsonDocument.ParseAsync(await secondRelationships.Content.ReadAsStreamAsync());
        Assert.Empty(secondJson.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ConceptWriteEndpoints_RequireRevisionsAndKeepOldReferencesReadable()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Original","metadata":{"customField":"keep","verified":true},"conceptType":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("\"1\"", create.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var duplicate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Duplicate","metadata":{},"conceptType":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Updated","metadata":{"title":"Updated"},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updated = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);

        using var move = AgentPost(
            $"/api/knowledge/concepts/{id:D}/move",
            """{"newReference":"concept:api/renamed-flow"}""");
        move.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        using var moved = await client.SendAsync(move);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("\"3\"", moved.Headers.ETag?.Tag);

        using var oldReference = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fwrite-flow");
        Assert.Equal(HttpStatusCode.OK, oldReference.StatusCode);
        using var oldJson = await JsonDocument.ParseAsync(await oldReference.Content.ReadAsStreamAsync());
        Assert.Equal("concept:api/renamed-flow", oldJson.RootElement.GetProperty("reference").GetString());
        Assert.False(oldJson.RootElement.GetProperty("metadata").TryGetProperty("verified", out _));

        using var stale = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Stale","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"2\"");
        using var staleResponse = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleResponse.StatusCode);
    }

    [Fact]
    public async Task ConcurrentConceptUpdates_RejectOneStaleRevision()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/concurrent-flow","markdown":"# Original","metadata":{},"conceptType":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var first = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# First","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var second = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Second","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        var responses = await Task.WhenAll(client.SendAsync(first), client.SendAsync(second));
        var results = await Task.WhenAll(responses.Select(async response =>
            (response.StatusCode, Body: await response.Content.ReadAsStringAsync())));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.True(
            responses.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed) == 1,
            string.Join(Environment.NewLine, results.Select(result => $"{result.StatusCode}: {result.Body}")));
        foreach (var response in responses)
            response.Dispose();
    }

    private static string AddAttribution(string body)
    {
        var root = JsonNode.Parse(body)!.AsObject();
        root["attribution"] ??= JsonSerializer.SerializeToNode(new { kind = "agent", label = "knowledge API tests" });
        return root.ToJsonString();
    }

    private static HttpRequestMessage AgentPost(string path, string body)
    {
        if (path.StartsWith("/api/knowledge/concepts", StringComparison.Ordinal))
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
            Content = new StringContent(AddAttribution(body), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }
}
