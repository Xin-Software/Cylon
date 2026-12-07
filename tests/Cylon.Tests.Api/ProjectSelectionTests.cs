using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    public async Task Projects_IsolatePlansWorkItemsAndAuditWhenACheckoutDisappears()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var first = await Create(client, "First");
        var second = await Create(client, "Second");
        var commonDirectory = Path.Combine(factory.WorkspaceRoot, ".git");
        using var linked = await client.PostAsJsonAsync($"/api/projects/{first}/checkouts", new
        {
            commonDirectory, attribution = new { kind = "agent" }
        });
        linked.EnsureSuccessStatusCode();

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
        Directory.Move(commonDirectory, Path.Combine(factory.WorkspaceRoot, "moved-git"));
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
    [InlineData("/api/work-items/changes")]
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
    public async Task GlobalSettings_CanBeSavedWithoutSelectingAProject()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var transport = factory.CreateClient();
        var client = new Cylon.Frontend.Api.CylonApiClient(transport);
        var initial = await client.GetModelRoutingSettingsAsync();
        await client.SaveModelRoutingSettingsAsync(initial.Value with { Low = "global" }, initial.ETag);
        Assert.Equal("global", (await client.GetModelRoutingSettingsAsync()).Value.Low);
        using var file = JsonDocument.Parse(File.ReadAllText(factory.DatabasePath + ".model-routing.json"));
        Assert.Equal("global", file.RootElement.GetProperty("low").GetString());
    }

    [Fact]
    public async Task FileEdit_ChangesHandoffsAcrossProjectsAndInvalidatesEarlierRoutingVersions()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var firstTransport = factory.CreateClient();
        using var secondTransport = factory.CreateClient();
        var firstId = await Create(firstTransport, "First");
        var secondId = await Create(secondTransport, "Second");
        var first = new Cylon.Frontend.Api.CylonApiClient(firstTransport) { ProjectId = firstId };
        var initial = await first.GetModelRoutingSettingsAsync();
        await first.SaveModelRoutingSettingsAsync(initial.Value with { Low = "first-model" }, initial.ETag);
        firstTransport.DefaultRequestHeaders.Add("X-Cylon-Project", firstId.ToString());
        secondTransport.DefaultRequestHeaders.Add("X-Cylon-Project", secondId.ToString());

        async Task<string> ReadyItem(HttpClient transport)
        {
            using var created = await transport.PostAsJsonAsync("/api/work-items", new
            {
                title = "First item", description = "Test", kind = "general", difficulty = "low",
                attribution = new { kind = "agent" }
            });
            created.EnsureSuccessStatusCode();
            var itemId = (await created.Content.ReadFromJsonAsync<Project>())!.Id;
            var itemPath = $"/api/work-items/{itemId}";
            using var ready = new HttpRequestMessage(HttpMethod.Post, $"{itemPath}/ready")
            {
                Content = JsonContent.Create(new { attribution = new { kind = "agent" } })
            };
            ready.Headers.Add("If-Match", "\"1\"");
            using var markedReady = await transport.SendAsync(ready);
            markedReady.EnsureSuccessStatusCode();
            return itemPath;
        }

        var itemPath = await ReadyItem(firstTransport);
        var secondPath = await ReadyItem(secondTransport);
        using var handoff = await firstTransport.GetAsync($"{itemPath}/handoff/");
        var route = await handoff.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, handoff.StatusCode);
        Assert.Equal("first-model", route.GetProperty("model").GetString());
        Assert.Equal(2, route.GetProperty("routingVersion").GetInt32());
        using var otherHandoff = await secondTransport.GetAsync($"{itemPath}/handoff/");
        Assert.Equal(HttpStatusCode.NotFound, otherHandoff.StatusCode);

        async Task<HttpStatusCode> Block(HttpClient transport, int version)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{itemPath}/block-routing/")
            {
                Content = JsonContent.Create(new
                {
                    requestedModel = "first-model", harness = "codex", reason = "Unsupported model",
                    routingVersion = version, attribution = new { kind = "agent" }
                })
            };
            request.Headers.IfMatch.Add(handoff.Headers.ETag!);
            using var response = await transport.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.NotFound, await Block(secondTransport, 2));
        await File.WriteAllTextAsync(factory.DatabasePath + ".model-routing.json", """{"low":"edited"}""");
        foreach (var (transport, path) in new[] { (firstTransport, itemPath), (secondTransport, secondPath) })
        {
            var updated = await transport.GetFromJsonAsync<JsonElement>($"{path}/handoff");
            Assert.Equal("edited", updated.GetProperty("model").GetString());
        }
        Assert.Equal(HttpStatusCode.PreconditionFailed, await Block(firstTransport, 2));
        Assert.Equal(HttpStatusCode.OK, await Block(firstTransport, 3));
        var item = await firstTransport.GetFromJsonAsync<JsonElement>(itemPath);
        Assert.Equal("blocked", item.GetProperty("status").GetString());
    }

    [Fact]
    public async Task WorkActorRoutes_UseTheProjectStoreAndPreserveRetirement()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var project = await Create(client, "First");
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());

        using var actor = await client.GetAsync($"/api/work-actors/{Guid.NewGuid()}");
        using var retired = await client.GetAsync("/api/work-actors/browser");
        Assert.Equal(HttpStatusCode.NotFound, actor.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, retired.StatusCode);
    }

    [Fact]
    public async Task HostContract_DescribesProjectHeader()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/openapi/v1.json");
        var paths = document.GetProperty("paths");
        var parameters = paths.GetProperty("/api/plans").GetProperty("get").GetProperty("parameters");
        Assert.Contains(parameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Project" && parameter.GetProperty("required").GetBoolean());
        var settings = paths.GetProperty("/api/settings/model-routing").GetProperty("get");
        if (settings.TryGetProperty("parameters", out var globalParameters))
            Assert.DoesNotContain(globalParameters.EnumerateArray(), parameter =>
                parameter.GetProperty("name").GetString() == "X-Cylon-Project");
    }

    private static async Task<Guid> Create(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>())!.Id;
    }

    private sealed record Project(Guid Id);
}
