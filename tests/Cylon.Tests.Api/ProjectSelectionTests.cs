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
    [InlineData("/api/settings/model-routing")]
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
    public async Task ModelRouting_RejectsUnknownProjectsAndBlocksSharedStorage()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var project = await Create(client, "First");
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put })
        {
            using var unknown = new HttpRequestMessage(method, "/api/settings/model-routing");
            if (method == HttpMethod.Put) unknown.Content = JsonContent.Create(new { });
            unknown.Headers.Add("X-Cylon-Project", Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(unknown)).StatusCode);
            using var known = new HttpRequestMessage(method, "/api/settings/model-routing");
            if (method == HttpMethod.Put) known.Content = JsonContent.Create(new { });
            known.Headers.Add("X-Cylon-Project", project.ToString());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(known)).StatusCode);
        }
    }

    [Fact]
    public async Task HostContract_DescribesProjectHeader()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/openapi/v1.json");
        foreach (var path in new[] { "/api/plans", "/api/settings/model-routing" })
        {
            var parameters = document.GetProperty("paths").GetProperty(path).GetProperty("get").GetProperty("parameters");
            Assert.Contains(parameters.EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "X-Cylon-Project" && parameter.GetProperty("required").GetBoolean());
        }
    }

    private static async Task<Guid> Create(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>())!.Id;
    }

    private sealed record Project(Guid Id);
}
