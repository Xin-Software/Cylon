using System.Net;
using System.Net.Http.Json;

namespace Cylon.Tests.Api;

public sealed class CentralKnowledgeWorkspaceTests
{
    [Fact]
    public async Task Project_and_branch_select_isolated_workspaces_without_checkouts()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        Directory.Delete(factory.WorkspaceRoot, recursive: true);
        async Task<Guid> Project(string name)
        {
            using var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Identity>())!.Id;
        }
        async Task<Workspace> Register(Guid project, string branch)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/workspaces")
            { Content = JsonContent.Create(new { branch, attribution = new { kind = "agent" } }) };
            request.Headers.Add("X-Cylon-Project", project.ToString());
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Workspace>())!;
        }
        async Task<HttpStatusCode> Read(Guid project, Guid workspace)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/knowledge/documents");
            request.Headers.Add("X-Cylon-Project", project.ToString());
            request.Headers.Add("X-Cylon-Workspace", workspace.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        var first = await Project("First");
        var second = await Project("Second");
        var main = await Register(first, "main");
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Register(first, "main"))),
            workspace => Assert.Equal(main.Id, workspace.Id));
        using (var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/workspaces"))
        {
            listRequest.Headers.Add("X-Cylon-Project", first.ToString());
            using var listResponse = await client.SendAsync(listRequest);
            var list = await listResponse.Content.ReadFromJsonAsync<WorkspaceList>();
            Assert.Equal(main.Id, Assert.Single(list!.Items).Id);
        }
        var feature = await Register(first, "feature");
        var other = await Register(second, "main");
        Assert.NotEqual(main.Id, feature.Id);
        Assert.NotEqual(main.Id, other.Id);
        using (var write = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/concepts")
        {
            Content = JsonContent.Create(new { reference = "concept:test/isolated", markdown = "# Isolated", title = "Isolated", description = "", type = "guidance", attribution = new { kind = "agent" } })
        })
        {
            write.Headers.Add("X-Cylon-Project", first.ToString());
            write.Headers.Add("X-Cylon-Workspace", main.Id.ToString());
            using var result = await client.SendAsync(write);
            Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        }
        async Task<HttpStatusCode> Find(Guid project, Guid workspace)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/knowledge/documents/by-reference?reference=concept%3Atest%2Fisolated");
            request.Headers.Add("X-Cylon-Project", project.ToString());
            request.Headers.Add("X-Cylon-Workspace", workspace.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Find(first, main.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Find(first, feature.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Find(second, other.Id));
        Assert.Equal(HttpStatusCode.OK, await Read(first, main.Id));
        Assert.Equal(HttpStatusCode.OK, await Read(first, feature.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Read(second, main.Id));
    }

    private sealed record Identity(Guid Id);
    private sealed record Workspace(Guid Id, string Branch);
    private sealed record WorkspaceList(Workspace[] Items);
}
