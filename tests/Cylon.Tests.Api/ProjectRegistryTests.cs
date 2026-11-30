using System.Net;
using System.Net.Http.Json;

namespace Cylon.Tests.Api;

public sealed class ProjectRegistryTests
{
    [Fact]
    public async Task RegistrationAndRename_RejectCollisionsAndPreserveIds()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First Project");
        var second = await Create(client, "Second Project");

        var collision = await client.PostAsJsonAsync("/api/projects", new { name = "First project", attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        var renameCollision = await client.PutAsJsonAsync($"/api/projects/{second.Id}/name", new { name = "First Project", attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.Conflict, renameCollision.StatusCode);

        var renamed = await client.PutAsJsonAsync($"/api/projects/{first.Id}/name", new { name = "New Name", attribution = new { kind = "agent" } });
        renamed.EnsureSuccessStatusCode();
        var updated = (await renamed.Content.ReadFromJsonAsync<Project>())!;
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal("new-name", updated.Slug);
        var reused = await Create(client, "First Project");
        Assert.NotEqual(first.Id, reused.Id);
    }

    [Fact]
    public async Task Registration_RejectsEmptySlugsAndPersistsAcrossHostRestarts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-projects-{Guid.NewGuid():N}.sqlite");
        try
        {
            Guid id;
            using (var factory = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false, hostMode: true))
            using (var client = factory.CreateClient())
            {
                var invalid = await client.PostAsJsonAsync("/api/projects", new { name = "!!!", attribution = new { kind = "agent" } });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                id = (await Create(client, "Example Project")).Id;
            }

            using var restarted = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false, hostMode: true);
            using var nextClient = restarted.CreateClient();
            var projects = (await nextClient.GetFromJsonAsync<ProjectList>("/api/projects"))!;
            Assert.Contains(projects.Items, project => project.Id == id && project.Slug == "example-project");
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
                File.Delete(file);
        }
    }

    [Fact]
    public async Task Registration_RejectsConcurrentSlugCollisions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-projects-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var first = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false, hostMode: true);
            using var firstClient = first.CreateClient();
            using var second = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false, hostMode: true);
            using var secondClient = second.CreateClient();
            var requests = Enumerable.Range(0, 8).Select(index => (index % 2 == 0 ? firstClient : secondClient)
                .PostAsJsonAsync("/api/projects", new { name = "Concurrent Project", attribution = new { kind = "agent" } }));
            var responses = await Task.WhenAll(requests);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            var firstList = (await firstClient.GetFromJsonAsync<ProjectList>("/api/projects"))!;
            var secondList = (await secondClient.GetFromJsonAsync<ProjectList>("/api/projects"))!;
            Assert.Equal(Assert.Single(firstList.Items), Assert.Single(secondList.Items));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
                File.Delete(file);
        }
    }

    [Fact]
    public async Task RepositoryApi_DoesNotExposeOrCreateProjectRegistry()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/projects", new { name = "Example", attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.False(File.Exists(factory.DatabasePath + ".projects.sqlite"));
    }

    [Fact]
    public async Task CheckoutLinks_RequireExplicitAssociationAndRejectConflicts()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First");
        var second = await Create(client, "Second");
        var body = new { commonDirectory = "/repo/.git", attribution = new { kind = "agent" } };
        var link = await client.PostAsJsonAsync($"/api/projects/{first.Id}/checkouts", body);
        link.EnsureSuccessStatusCode();
        var resolve = await client.GetFromJsonAsync<CheckoutLink>("/api/projects/checkouts?commonDirectory=%2Frepo%2F.git");
        Assert.Equal(first.Id, resolve!.ProjectId);
        var conflict = await client.PostAsJsonAsync($"/api/projects/{second.Id}/checkouts", body);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var missing = await client.GetAsync("/api/projects/checkouts?commonDirectory=%2Fclone%2F.git");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task CheckoutLinks_MovePreservesProjectAndRejectsAnotherProjectsPath()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First");
        var second = await Create(client, "Second");
        var attribution = new { kind = "agent" };
        (await client.PostAsJsonAsync($"/api/projects/{first.Id}/checkouts", new { commonDirectory = "/old/.git", attribution })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/projects/{second.Id}/checkouts", new { commonDirectory = "/other/.git", attribution })).EnsureSuccessStatusCode();
        var conflict = await client.PutAsJsonAsync($"/api/projects/{first.Id}/checkouts", new { oldCommonDirectory = "/old/.git", commonDirectory = "/other/.git", attribution });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var move = await client.PutAsJsonAsync($"/api/projects/{first.Id}/checkouts", new { oldCommonDirectory = "/old/.git", commonDirectory = "/new/.git", attribution });
        move.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/projects/checkouts?commonDirectory=%2Fold%2F.git")).StatusCode);
        var links = (await client.GetFromJsonAsync<CheckoutList>($"/api/projects/{first.Id}/checkouts"))!;
        Assert.Equal("/new/.git", Assert.Single(links.Items).CommonDirectory);
    }

    [Fact]
    public async Task RegisterCheckout_ReusesLinkedProjectAndRejectsSlugCollisions()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var attribution = new { kind = "agent" };
        var request = new { name = "Example", commonDirectory = "/repo/.git", attribution };
        var first = await client.PostAsJsonAsync("/api/projects/register-checkout", request);
        first.EnsureSuccessStatusCode();
        var project = (await first.Content.ReadFromJsonAsync<Project>())!;
        var second = await client.PostAsJsonAsync("/api/projects/register-checkout", request);
        Assert.Equal(project.Id, (await second.Content.ReadFromJsonAsync<Project>())!.Id);
        var collision = await client.PostAsJsonAsync("/api/projects/register-checkout", new { name = "Example", commonDirectory = "/clone/.git", attribution });
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.Single((await client.GetFromJsonAsync<ProjectList>("/api/projects"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/projects/checkouts?commonDirectory=%2Fclone%2F.git")).StatusCode);
    }

    [Fact]
    public async Task Unregister_RemovesAllLinksAndAllowsANewProject()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var project = await Create(client, "Example");
        var attribution = new { kind = "agent" };
        (await client.PostAsJsonAsync($"/api/projects/{project.Id}/checkouts", new { commonDirectory = "/repo/.git", attribution })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/projects/{project.Id}/checkouts", new { commonDirectory = "/clone/.git", attribution })).EnsureSuccessStatusCode();
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/projects/{project.Id}") { Content = JsonContent.Create(new { attribution }) };
        (await client.SendAsync(request)).EnsureSuccessStatusCode();
        Assert.Empty((await client.GetFromJsonAsync<ProjectList>("/api/projects"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/projects/checkouts?commonDirectory=%2Frepo%2F.git")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<CheckoutList>($"/api/projects/{project.Id}/checkouts"))!.Items);
        Assert.NotEqual(project.Id, (await Create(client, "Example")).Id);
    }

    private sealed record CheckoutList(CheckoutLink[] Items);
    private sealed record CheckoutLink(Guid ProjectId, string CommonDirectory);

    private static async Task<Project> Create(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>())!;
    }

    private sealed record ProjectList(Project[] Items);
    private sealed record Project(Guid Id, string Name, string Slug);
}
