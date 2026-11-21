using System.Net;
using System.Net.Http.Json;
using Cylon.Application.Contracts.Knowledge;

namespace Cylon.Tests.Api;

public sealed class KnowledgeWorkspaceTests
{
    [Theory]
    [InlineData(null, HttpStatusCode.BadRequest)]
    [InlineData("../../outside.sqlite", HttpStatusCode.BadRequest)]
    [InlineData("a0bc40c2-c1af-45d2-8896-2766a6763496", HttpStatusCode.NotFound)]
    public async Task Invalid_workspace_requests_stop_before_persistence(string? id, HttpStatusCode expected)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Remove(KnowledgeWorkspaceIdentity.Header);
        if (id != null)
            client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, id);
        using var read = await client.GetAsync("/api/knowledge/documents");
        using var write = await client.PostAsJsonAsync("/api/knowledge/concepts", new { });
        Assert.Equal(expected, read.StatusCode);
        Assert.Equal(expected, write.StatusCode);
        Assert.False(File.Exists(factory.MainWorkspace.DatabasePath));
        Assert.False(File.Exists(factory.DatabasePath));
    }

    [Fact]
    public async Task Main_discovery_returns_registered_ID_and_branch_change_blocks_requests()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Remove(KnowledgeWorkspaceIdentity.Header);
        var main = await client.GetFromJsonAsync<KnowledgeWorkspaceIdentity>("/api/workspaces/main");
        Assert.Equal(factory.MainWorkspace.Id, main!.Id);
        client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, main.Id.ToString());
        factory.Git("symbolic-ref", "HEAD", "refs/heads/changed");
        using var response = await client.GetAsync("/api/knowledge/documents");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(File.Exists(factory.MainWorkspace.DatabasePath));
        Assert.False(File.Exists(factory.DatabasePath));
        using var shared = await client.GetAsync("/api/plans");
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
    }
}
