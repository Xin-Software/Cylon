using System.Net;
using System.Net.Http.Json;

namespace Cylon.Tests.Api;

public sealed class ProjectSelectionTests
{
    [Fact]
    public async Task ScopedRequests_RequireKnownProjectsAndKeepConcurrentSelectionsSeparate()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First");
        var second = await Create(client, "Second");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/plans")).StatusCode);
        using var unknown = new HttpRequestMessage(HttpMethod.Get, "/api/plans");
        unknown.Headers.Add("X-Cylon-Project", Guid.NewGuid().ToString());
        var unknownResponse = await client.SendAsync(unknown);
        Assert.Equal(HttpStatusCode.NotFound, unknownResponse.StatusCode);
        Assert.Contains("project_not_found", await unknownResponse.Content.ReadAsStringAsync());

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(async index =>
        {
            var id = index % 2 == 0 ? first : second;
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/plans");
            request.Headers.Add("X-Cylon-Project", id.ToString());
            var response = await client.SendAsync(request);
            return (id, response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));
        Assert.All(responses, response =>
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains(response.id.ToString(), response.Body);
        });
    }

    [Theory]
    [InlineData("/api/plans")]
    [InlineData("/api/work-items")]
    [InlineData("/api/work-actors")]
    [InlineData("/api/knowledge/documents")]
    [InlineData("/api/workspaces/main")]
    public async Task ScopedRoutes_RejectMissingAndMalformedIds(string path)
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path)).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Cylon-Project", "not-a-guid");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task HostContract_DescribesProjectHeader()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/openapi/v1.json");
        var parameters = document.GetProperty("paths").GetProperty("/api/plans").GetProperty("get").GetProperty("parameters");
        Assert.Contains(parameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Project" && parameter.GetProperty("required").GetBoolean());
    }

    private static async Task<Guid> Create(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>())!.Id;
    }

    private sealed record Project(Guid Id);
}
