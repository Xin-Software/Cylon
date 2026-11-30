using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Cylon.Tests.Api;

public sealed class BrowserWorkActorSelectionApiTests
{
    [Fact]
    public async Task BrowserSelectionRoutes_AreDocumentedAsRetired()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var paths = document.RootElement.GetProperty("paths");
        foreach (var method in new[] { "get", "put" })
        {
            var operation = paths.GetProperty("/api/work-actors/browser").GetProperty(method);
            Assert.True(operation.GetProperty("responses").TryGetProperty("410", out _));
            Assert.Contains(
                "actor_api_retired",
                operation.GetProperty("description").GetString(),
                StringComparison.Ordinal);
            Assert.False(operation.TryGetProperty("requestBody", out _));
        }
    }

    [Fact]
    public async Task RetiredSelection_ReturnsGoneEvenWhenCallerProvidesLegacyFields()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/work-actors/browser")
        {
            Content = JsonContent.Create(new { actorId = Guid.NewGuid() })
        };
        request.Headers.Add("X-Cylon-Client", "browser");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("actor_api_retired", problem.RootElement.GetProperty("code").GetString());
    }
}
