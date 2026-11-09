using System.Net;
using System.Text;
using System.Text.Json;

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
        var imported = importJson.RootElement.GetProperty("importedDocuments").GetInt32();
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

        using var historicalRead = await client.GetAsync(
            "/api/knowledge/documents/by-reference/revisions?reference=concept%3Adomain%2Fwork-item-versioning");
        Assert.Equal(HttpStatusCode.OK, historicalRead.StatusCode);
    }

    private static async Task<HttpResponseMessage> ImportAsync(HttpClient client)
    {
        using var request = AgentPost("/api/knowledge/imports", "{}");
        return await client.SendAsync(request);
    }

    private static HttpRequestMessage AgentPost(string path, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "agent");
        return request;
    }
}
