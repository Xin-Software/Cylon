using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Application.Knowledge;

public sealed class OllamaKnowledgeEmbeddingServiceTests
{
    [Fact]
    public async Task EmbedAsync_UsesLocalNomicQueryPrefixAndReturnsVector()
    {
        string? requestBody = null;
        using var client = new HttpClient(new StubHttpMessageHandler(async request =>
        {
            requestBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"embeddings":[[0.25,0.5]]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }));
        var service = new OllamaKnowledgeEmbeddingService(client, new Uri("http://127.0.0.1:11434"), "nomic-embed-text:latest");

        var result = await service.EmbedAsync("revision history", KnowledgeEmbeddingPurpose.Query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { 0.25f, 0.5f }, result.Value!);
        using var document = JsonDocument.Parse(requestBody!);
        Assert.Equal("nomic-embed-text:latest", document.RootElement.GetProperty("model").GetString());
        Assert.False(document.RootElement.GetProperty("truncate").GetBoolean());
        Assert.Equal("search_query: revision history", document.RootElement.GetProperty("input")[0].GetString());
    }

    [Fact]
    public async Task EmbedAsync_WhenModelRejectsOversizedInputReturnsFailure()
    {
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest))));
        var service = new OllamaKnowledgeEmbeddingService(
            client,
            new Uri("http://127.0.0.1:11434"),
            "nomic-embed-text:latest");

        var result = await service.EmbedAsync(new string('x', 20_000), KnowledgeEmbeddingPurpose.Document);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Constructor_WithNonLoopbackEndpoint_Throws()
    {
        using var client = new HttpClient();

        Assert.Throws<ArgumentException>(() =>
            new OllamaKnowledgeEmbeddingService(client, new Uri("https://example.test"), "nomic-embed-text:latest"));
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => sendAsync(request);
    }
}
