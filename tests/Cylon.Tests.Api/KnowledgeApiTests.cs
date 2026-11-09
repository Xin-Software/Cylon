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

    private static Task<HttpResponseMessage> ImportAsync(HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/imports")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "agent");
        return client.SendAsync(request);
    }
}
