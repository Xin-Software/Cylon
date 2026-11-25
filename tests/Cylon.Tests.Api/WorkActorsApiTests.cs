using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cylon.Application.Auditing;
using Cylon.Domain.WorkActors;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Tests.Api;

public sealed class WorkActorsApiTests
{
    [Fact]
    public async Task ProvisionHuman_ReturnsRetiredWithoutWritingActorOrAudit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-actors/humans")
        {
            Content = new StringContent("""{"displayName":"Operator"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "browser");

        using var response = await client.SendAsync(request);

        await AssertRetiredAsync(response);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        AssertNoActors(factory.DatabasePath);
    }

    [Fact]
    public async Task ReadActor_ReturnsExistingLegacyActor()
    {
        using var factory = new ApiFactory();
        var id = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var actor = WorkActor.New(new WorkActorId(id), WorkActorKind.Human, "Legacy human", null, 1, true).Value!;
        using (var scope = factory.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
                Task.FromResult(scope.ServiceProvider.GetRequiredService<IStore<WorkActor, WorkActorId>>().Add(actor)));
            Assert.True(result.IsSuccess, result.Error?.Message);
        }

        using var client = factory.CreateClient();
        using var response = await client.GetAsync($"/api/work-actors/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var read = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, read.GetProperty("id").GetGuid());
        Assert.Equal("human", read.GetProperty("kind").GetString());
        Assert.Equal("Legacy human", read.GetProperty("displayName").GetString());
        Assert.Equal(1, read.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task ReadActor_WithUnknownId_ReturnsNotFound()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/work-actors/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task BrowserSelectionRoutes_ReturnRetiredWithoutChangingConfiguration()
    {
        var directory = CreateTestDirectory();
        var configPath = Path.Combine(directory, "config.json");
        const string configuration = """{"browserActorId":"33333333-3333-4333-8333-333333333333","keep":true}""";
        File.WriteAllText(configPath, configuration);

        try
        {
            using var factory = new ApiFactory(repositoryConfigPath: configPath);
            using var client = factory.CreateClient();

            using var get = await client.GetAsync("/api/work-actors/browser");
            await AssertRetiredAsync(get);
            using var putRequest = new HttpRequestMessage(HttpMethod.Put, "/api/work-actors/browser")
            {
                Content = JsonContent.Create(new { actorId = Guid.NewGuid() })
            };
            using var put = await client.SendAsync(putRequest);
            await AssertRetiredAsync(put);

            Assert.Equal(configuration, File.ReadAllText(configPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StartupAndBusinessWrites_IgnoreObsoleteActorConfiguration()
    {
        var directory = CreateTestDirectory();
        var configPath = Path.Combine(directory, "config.json");
        File.WriteAllText(configPath, "{ malformed legacy configuration");

        try
        {
            using var factory = new ApiFactory(
                browserActorId: "not-a-guid",
                agentActorId: "also-not-a-guid",
                repositoryConfigPath: configPath);
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-items")
            {
                Content = new StringContent(
                    """{"title":"No actor setup","description":"The API uses caller attribution.","kind":"general","difficulty":"medium","attribution":{"kind":"agent","label":"test caller"}}""",
                    Encoding.UTF8,
                    "application/json")
            };

            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, "same_origin_required")]
    [InlineData("http://untrusted.invalid", "cross_origin_request")]
    public async Task RetiredProvisioning_StillRejectsInvalidOrigin(string? origin, string code)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClientWithoutOrigin();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-actors/humans")
        {
            Content = new StringContent("""{"displayName":"Operator"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "agent");
        if (origin is not null)
            request.Headers.Add("Origin", origin);

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public async Task RetiredSelection_ControlTokenDoesNotBypassOriginValidation()
    {
        using var factory = new ApiFactory(controlToken: "control-token");
        using var client = factory.CreateClientWithoutOrigin();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/work-actors/browser")
        {
            Content = JsonContent.Create(new { actorId = Guid.NewGuid() })
        };
        request.Headers.Add("X-Cylon-Control-Token", "control-token");

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "same_origin_required");
    }

    private static async Task AssertRetiredAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        await AssertProblemAsync(response, HttpStatusCode.Gone, "actor_api_retired");
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("traceId").GetString()));
    }

    private static string CreateTestDirectory()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"actor-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void AssertNoActors(string databasePath)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM work_actors";
        Assert.Equal(0L, query.ExecuteScalar());
    }
}
