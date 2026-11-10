using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cylon.Application.Auditing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class WorkActorsApiTests
{
    [Fact]
    public async Task ProvisionAndReadHuman_ReturnsActiveHumanAndAuditEvent()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = Provision("""{"displayName":"Operator"}""");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal($"/api/work-actors/{id}", response.Headers.Location?.OriginalString);
        using var read = await client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var actor = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, actor.GetProperty("id").GetGuid());
        Assert.Equal("human", actor.GetProperty("kind").GetString());
        Assert.Equal("Operator", actor.GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, actor.GetProperty("profileId").ValueKind);
        Assert.True(actor.GetProperty("isActive").GetBoolean());
        Assert.Equal(1, actor.GetProperty("version").GetInt32());
        using var scope = factory.Services.CreateScope();
        var events = await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAsync(id);
        Assert.Single(events);
        Assert.EndsWith("WorkActorCreated", events[0].EventType);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"displayName":null}""")]
    [InlineData("""{"displayName":""}""")]
    [InlineData("""{"displayName":"   "}""")]
    [InlineData("""{"displayName":42}""")]
    [InlineData("null")]
    [InlineData("{")]
    public async Task ProvisionHuman_WithInvalidName_DoesNotWrite(string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = Provision(body);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        AssertNoActors(factory.DatabasePath);
    }

    [Fact]
    public async Task ProvisionHuman_WithAuditFailure_RollsBackActorAndAudit()
    {
        using var factory = new ApiFactory();
        using var failingFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddScoped<IAuditLog, FailingAuditLog>()));
        using var client = failingFactory.CreateClient();
        using var request = Provision("""{"displayName":"Operator"}""");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertNoActors(factory.DatabasePath);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task ProvisionHuman_WithRepeatedRequest_CreatesDistinctActors()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var first = Provision("""{"displayName":"Operator"}""");
        using var second = Provision("""{"displayName":"Operator"}""");
        using var firstResponse = await client.SendAsync(first);
        using var secondResponse = await client.SendAsync(second);

        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondResponse.StatusCode);
        Assert.NotEqual(firstResponse.Headers.Location, secondResponse.Headers.Location);
    }

    [Fact]
    public async Task ReadHuman_WithUnknownId_ReturnsNotFound()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/work-actors/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(null, null, HttpStatusCode.BadRequest)]
    [InlineData("browser", "http://untrusted.invalid", HttpStatusCode.BadRequest)]
    [InlineData("browser", null, HttpStatusCode.BadRequest)]
    public async Task ProvisionHuman_WithInvalidBoundary_DoesNotWrite(
        string? clientHeader, string? origin, HttpStatusCode expected)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClientWithoutOrigin();
        using var request = Provision("""{"displayName":"Operator"}""");
        request.Headers.Remove("X-Cylon-Client");
        if (clientHeader is not null)
            request.Headers.Add("X-Cylon-Client", clientHeader);
        if (origin is not null)
            request.Headers.Add("Origin", origin);

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(
            origin is null ? "same_origin_required" : "cross_origin_request",
            problem.RootElement.GetProperty("code").GetString());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    private static HttpRequestMessage Provision(string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/work-actors/humans")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "agent");
        return request;
    }

    private static void AssertNoActors(string databasePath)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM work_actors";
        Assert.Equal(0L, query.ExecuteScalar());
    }

    private sealed class FailingAuditLog : IAuditLog
    {
        public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Error("Audit failure.").ToFailureResult<Unit>());

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(
            Guid aggregateId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }
}
