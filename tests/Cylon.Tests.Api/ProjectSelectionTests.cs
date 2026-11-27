using System.Net;
using System.Net.Http.Json;
using Cylon.Api.Projects;
using Cylon.Application.Auditing;
using Microsoft.Extensions.DependencyInjection;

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
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });
    }

    [Fact]
    public async Task FrontendClients_UseTheirSelectedProjectsForReadsAndWrites()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var transport = factory.CreateClient();
        var first = await Create(transport, "First");
        var second = await Create(transport, "Second");
        var firstClient = new Cylon.Frontend.Api.CylonApiClient(transport) { ProjectId = first };
        var secondClient = new Cylon.Frontend.Api.CylonApiClient(transport) { ProjectId = second };

        await firstClient.CreateWorkItemAsync("First item", "First", Cylon.Application.Contracts.WorkItems.WorkItemKind.General);
        await secondClient.CreateWorkItemAsync("Second item", "Second", Cylon.Application.Contracts.WorkItems.WorkItemKind.General);
        var firstItems = await firstClient.ListAllWorkItemsAsync(null, null);
        var secondItems = await secondClient.ListAllWorkItemsAsync(null, null);
        Assert.Equal("First item", Assert.Single(firstItems.Items).Title);
        Assert.Equal("Second item", Assert.Single(secondItems.Items).Title);
    }

    [Fact]
    public async Task Projects_IsolatePlansWorkItemsAndAudit()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First");
        var second = await Create(client, "Second");

        async Task<(Guid Plan, Guid Item)> CreateRecords(Guid project, string title)
        {
            async Task<Guid> Post(string path, object body)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
                request.Headers.Add("X-Cylon-Project", project.ToString());
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<Project>())!.Id;
            }
            var plan = await Post("/api/plans", new { title, body = "", attribution = new { kind = "agent" } });
            var item = await Post("/api/work-items", new { title, description = title, kind = "general", difficulty = "low", planId = plan, attribution = new { kind = "agent" } });
            return (plan, item);
        }

        var records = await Task.WhenAll(CreateRecords(first, "First records"), CreateRecords(second, "Second records"));
        async Task<HttpStatusCode> Get(Guid project, string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Cylon-Project", project.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        for (var i = 0; i < 2; i++)
        {
            var project = i == 0 ? first : second;
            var other = records[1 - i];
            Assert.Equal(HttpStatusCode.OK, await Get(project, $"/api/plans/{records[i].Plan}"));
            Assert.Equal(HttpStatusCode.OK, await Get(project, $"/api/work-items/{records[i].Item}"));
            Assert.Equal(HttpStatusCode.NotFound, await Get(project, $"/api/plans/{other.Plan}"));
            Assert.Equal(HttpStatusCode.NotFound, await Get(project, $"/api/work-items/{other.Item}"));
            using var scope = factory.Services.CreateScope();
            typeof(ProjectSelection).GetProperty(nameof(ProjectSelection.ProjectId))!.SetValue(
                scope.ServiceProvider.GetRequiredService<ProjectSelection>(), project);
            var audit = await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync();
            Assert.Equal(2, audit.Count);
            Assert.Contains(audit, entry => entry.AggregateId == records[i].Plan);
            Assert.Contains(audit, entry => entry.AggregateId == records[i].Item);
        }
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

    [Theory]
    [InlineData("/api/work-items/changes/")]
    [InlineData("/api/work-items/00000000-0000-0000-0000-000000000001/handoff/")]
    [InlineData("/api/work-items/00000000-0000-0000-0000-000000000001/block-routing/")]
    public async Task SharedWorkServices_RemainBlocked(string path)
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var project = await Create(client, "First");
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Cylon-Project", project.ToString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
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
