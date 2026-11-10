using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cylon.Api;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class BrowserWorkActorSelectionApiTests
{
    private static readonly Guid DefaultBrowserAttributionId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Fact]
    public async Task PutSelection_PersistsForRestartAndReportsCurrentEffectiveActor()
    {
        var directory = CreateTestDirectory();
        var databasePath = Path.Combine(directory, "work-items.sqlite");
        var configPath = Path.Combine(directory, "config.json");
        var selectedActorId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        File.WriteAllText(configPath, """{"unrelated":{"keep":true}}""");

        try
        {
            using (var factory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
            using (var client = factory.CreateClient())
            {
                await AddHumanActorAsync(factory, selectedActorId);
                using var before = await client.GetAsync("/api/work-actors/browser");
                using var beforeJson = await JsonDocument.ParseAsync(await before.Content.ReadAsStreamAsync());
                Assert.Equal(HttpStatusCode.OK, before.StatusCode);
                Assert.Equal(JsonValueKind.Null, beforeJson.RootElement.GetProperty("browserActorId").ValueKind);
                Assert.Equal(DefaultBrowserAttributionId,
                    beforeJson.RootElement.GetProperty("effectiveActorId").GetGuid());
                Assert.False(beforeJson.RootElement.GetProperty("restartRequired").GetBoolean());
                Assert.False(await ActorExistsAsync(factory, DefaultBrowserAttributionId));

                using var request = SelectionRequest(selectedActorId);
                request.Headers.Add("X-Cylon-Control-Token", "not-an-authorization-token");
                using var selected = await client.SendAsync(request);
                using var selectedJson = await JsonDocument.ParseAsync(await selected.Content.ReadAsStreamAsync());
                Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
                Assert.Equal(selectedActorId, selectedJson.RootElement.GetProperty("browserActorId").GetGuid());
                Assert.Equal(DefaultBrowserAttributionId,
                    selectedJson.RootElement.GetProperty("effectiveActorId").GetGuid());
                Assert.True(selectedJson.RootElement.GetProperty("restartRequired").GetBoolean());
            }

            using var config = JsonDocument.Parse(File.ReadAllText(configPath));
            Assert.True(config.RootElement.GetProperty("unrelated").GetProperty("keep").GetBoolean());

            using var restartedFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var restartedClient = restartedFactory.CreateClient();
            using var after = await restartedClient.GetAsync("/api/work-actors/browser");
            using var afterJson = await JsonDocument.ParseAsync(await after.Content.ReadAsStreamAsync());
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            Assert.Equal(selectedActorId, afterJson.RootElement.GetProperty("browserActorId").GetGuid());
            Assert.Equal(selectedActorId, afterJson.RootElement.GetProperty("effectiveActorId").GetGuid());
            Assert.False(afterJson.RootElement.GetProperty("restartRequired").GetBoolean());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PutSelection_RejectsMissingNonHumanAndInactiveActors()
    {
        var directory = CreateTestDirectory();

        try
        {
            using var factory = new ApiFactory(Path.Combine(directory, "work-items.sqlite"));
            using var client = factory.CreateClient();
            var agentId = Guid.Parse("44444444-4444-4444-8444-444444444444");
            var inactiveId = Guid.Parse("55555555-5555-4555-8555-555555555555");
            await AddAgentActorAsync(factory, agentId);
            await AddInactiveHumanActorAsync(factory, inactiveId);

            await AssertSelectionProblemAsync(client,
                Guid.Parse("33333333-3333-4333-8333-333333333333"), HttpStatusCode.NotFound, "actor_not_found");
            await AssertSelectionProblemAsync(client, agentId, HttpStatusCode.BadRequest, "actor_not_human");
            await AssertSelectionProblemAsync(client, inactiveId, HttpStatusCode.BadRequest, "actor_inactive");

            Assert.False(File.Exists(Path.Combine(directory, "config.json")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PutSelection_ControlTokenDoesNotReplaceMutationBoundaryHeaders()
    {
        using var factory = new ApiFactory(controlToken: "control-token");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/work-actors/browser")
        {
            Content = JsonContent.Create(new
            {
                actorId = Guid.Parse("33333333-3333-4333-8333-333333333333")
            })
        };
        request.Headers.Add("X-Cylon-Control-Token", "control-token");
        request.Headers.Add("Origin", "http://localhost");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("invalid_client", problem.RootElement.GetProperty("code").GetString());
    }

    private static string CreateTestDirectory()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"browser-actor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static HttpRequestMessage SelectionRequest(Guid actorId)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/work-actors/browser")
        {
            Content = JsonContent.Create(new { actorId })
        };
        request.Headers.Add("X-Cylon-Client", "browser");
        request.Headers.Add("Origin", "http://localhost");
        return request;
    }

    private static async Task AssertSelectionProblemAsync(
        HttpClient client,
        Guid actorId,
        HttpStatusCode status,
        string code)
    {
        using var request = SelectionRequest(actorId);
        using var response = await client.SendAsync(request);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
    }

    private static async Task AddHumanActorAsync(ApiFactory factory, Guid actorId)
    {
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Human,
            "Human", null, 1, true).Value!;
        await AddActorAsync(factory, actor);
    }

    private static async Task AddAgentActorAsync(ApiFactory factory, Guid actorId)
    {
        var profileId = new AgentProfileId(Guid.Parse("77777777-7777-4777-8777-777777777777"));
        var profile = AgentProfile.New(profileId, "Agent", "Provider", "Model").Value!;
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Agent,
            "Agent", profileId, 1, true).Value!;
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
        {
            var profileAdded = services.GetRequiredService<IStore<AgentProfile, AgentProfileId>>().Add(profile);
            return Task.FromResult(profileAdded.IsSuccess
                ? services.GetRequiredService<IStore<WorkActor, WorkActorId>>().Add(actor)
                : profileAdded);
        });
        Assert.True(result.IsSuccess);
    }

    private static async Task AddInactiveHumanActorAsync(ApiFactory factory, Guid actorId)
    {
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Human,
            "Inactive", null, 1, true).Value!;
        await AddActorAsync(factory, actor);
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IStore<WorkActor, WorkActorId>>();
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async cancellationToken =>
        {
            var loaded = await store.LoadAsync(new WorkActorId(actorId), cancellationToken);
            if (!loaded.IsSuccessGetValue(out var current))
                return loaded.Error.ToFailureResult<Unit>();
            var deactivated = current.Deactivate(new MutationContext(
                new WorkActorId(DefaultBrowserAttributionId), DateTimeOffset.UtcNow));
            if (!deactivated.IsSuccessGetValue(out var change))
                return deactivated.Error.ToFailureResult<Unit>();
            return await store.SaveAsync(change.Item1, cancellationToken);
        });
        Assert.True(result.IsSuccess);
    }

    private static async Task AddActorAsync(ApiFactory factory, WorkActor actor)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            Task.FromResult(services.GetRequiredService<IStore<WorkActor, WorkActorId>>().Add(actor)));
        Assert.True(result.IsSuccess);
    }

    private static async Task<bool> ActorExistsAsync(ApiFactory factory, Guid actorId)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            cancellationToken => services.GetRequiredService<IStore<WorkActor, WorkActorId>>()
                .LoadAsync(new WorkActorId(actorId), cancellationToken));
        return result.IsSuccess;
    }
}
