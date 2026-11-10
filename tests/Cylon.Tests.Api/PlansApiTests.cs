using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using Cylon.Application.Auditing;
using Cylon.Api.Plans;
using Cylon.Domain.WorkActors;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class PlansApiTests
{
    private const string Root = "/api/plans";
    private static readonly Guid BrowserActorId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Fact]
    public void PlanResponse_IncludesAgreementAttributionWithTheContractShape()
    {
        var agreedAt = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var attribution = new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Agent,
            "copilot",
            Cylon.Application.Contracts.AttributionSource.Caller);
        var plan = new Cylon.Application.Contracts.Plans.PlanReadModel(
            Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            "Plan",
            "Body",
            [],
            Cylon.Application.Contracts.Plans.PlanStatus.Agreed,
            2,
            1,
            1,
            null,
            agreedAt,
            agreedAt.AddMinutes(-1),
            agreedAt,
            attribution);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));

        var json = JsonSerializer.SerializeToElement(PlanApiResponse.From(plan), options);
        var agreementAttribution = json.GetProperty("agreementAttribution");

        Assert.Equal(3, agreementAttribution.EnumerateObject().Count());
        Assert.Equal("agent", agreementAttribution.GetProperty("kind").GetString());
        Assert.Equal("copilot", agreementAttribution.GetProperty("label").GetString());
        Assert.Equal("caller", agreementAttribution.GetProperty("source").GetString());
    }

    [Fact]
    public async Task CreateAndRead_ReturnsPlanAndVersion()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/plans")
        {
            Content = JsonContent.Create(new { title = "Plan", body = "Body" })
        };
        request.Headers.Add("X-Cylon-Client", "agent");
        request.Headers.Add("Origin", "http://localhost");

        using var created = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        Assert.Equal($"{Root}/{id}", created.Headers.Location?.OriginalString);
        using var read = await client.GetAsync($"/api/plans/{id}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var plan = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal("Plan", plan.RootElement.GetProperty("title").GetString());
        Assert.Equal("Body", plan.RootElement.GetProperty("body").GetString());
        Assert.Equal("draft", plan.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Mutations_RequireVersionsAndRevisions_AndApplyEveryPlanOperation()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        await AddBrowserActorAsync(factory);
        var id = await CreatePlanAsync(client);

        using (var missing = Mutation(HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated","expectedRevision":1}"""))
        using (var missingResponse = await client.SendAsync(missing))
            await AssertProblemAsync(missingResponse, HttpStatusCode.PreconditionRequired, "precondition_required");

        using (var malformed = Mutation(HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated","expectedRevision":1}""", "1"))
        using (var malformedResponse = await client.SendAsync(malformed))
            await AssertProblemAsync(malformedResponse, HttpStatusCode.BadRequest, "invalid_precondition");

        using (var missingRevision = Mutation(HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated"}""", "\"1\""))
        using (var missingRevisionResponse = await client.SendAsync(missingRevision))
            await AssertProblemAsync(missingRevisionResponse, HttpStatusCode.BadRequest, "invalid_request");

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/title",
            """{"title":"Updated","expectedRevision":1}""", 1);
        using (var stale = Mutation(HttpMethod.Put, $"{Root}/{id}/body", """{"body":"New body","expectedRevision":2}""", "\"1\""))
        using (var staleResponse = await client.SendAsync(stale))
            await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/body",
            """{"body":"New body","expectedRevision":2}""", 2);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"First","expectedRevision":3}""", 3);
        var checklist = await ReadPlanAsync(client, id);
        var firstItemId = checklist.RootElement.GetProperty("checklist")[0].GetProperty("id").GetGuid();

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{firstItemId}/checked",
            """{"isChecked":true,"expectedRevision":4}""", 4);
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{firstItemId}",
            """{"text":"First edited","expectedRevision":5}""", 5);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"Second","expectedRevision":6}""", 6);
        checklist = await ReadPlanAsync(client, id);
        var itemIds = checklist.RootElement.GetProperty("checklist").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToArray();
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/order",
            JsonSerializer.Serialize(new { itemIds = itemIds.Reverse().ToArray(), expectedRevision = 7 }), 7);
        await SendMutationAsync(client, HttpMethod.Delete, $"{Root}/{id}/checklist/{firstItemId}",
            """{"expectedRevision":8}""", 8);

        using (var agree = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
                   """{"expectedRevision":9,"actorId":"33333333-3333-4333-8333-333333333333","now":"2000-01-01T00:00:00Z"}""", "\"9\"", "browser"))
        using (var agreeResponse = await client.SendAsync(agree))
            Assert.Equal(HttpStatusCode.OK, agreeResponse.StatusCode);

        var agreed = await ReadPlanAsync(client, id);
        Assert.Equal("agreed", agreed.RootElement.GetProperty("status").GetString());
        Assert.Equal(BrowserActorId, agreed.RootElement.GetProperty("agreedBy").GetGuid());
        Assert.Equal(9, agreed.RootElement.GetProperty("agreedRevision").GetInt32());

        using (var withdrawal = Mutation(HttpMethod.Post, $"{Root}/{id}/withdrawal",
                   """{"expectedRevision":9}""", "\"10\"", "browser"))
        using (var withdrawalResponse = await client.SendAsync(withdrawal))
            Assert.Equal(HttpStatusCode.OK, withdrawalResponse.StatusCode);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/close",
            """{"expectedRevision":9}""", 11);

        var closed = await ReadPlanAsync(client, id);
        Assert.Equal("closed", closed.RootElement.GetProperty("status").GetString());
        Assert.Equal(12, closed.RootElement.GetProperty("version").GetInt32());

        using var secondPlanFactory = new ApiFactory();
        using var secondClient = secondPlanFactory.CreateClient();
        var secondId = await CreatePlanAsync(secondClient);
        await SendMutationAsync(secondClient, HttpMethod.Post, $"{Root}/{secondId}/abandon",
            """{"expectedRevision":1}""", 1);
        var abandoned = await ReadPlanAsync(secondClient, secondId);
        Assert.Equal("abandoned", abandoned.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Agreement_WhenConfiguredActorIsMissing_ReportsActorSelectionAction()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);

        using var request = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":1}""", "\"1\"", "browser");
        using var response = await client.SendAsync(request);

        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("configured_actor_missing", problem.RootElement.GetProperty("code").GetString());
        var detail = problem.RootElement.GetProperty("detail").GetString();
        Assert.Contains("PUT /api/work-actors/browser", detail);
        Assert.Contains("restart the API", detail);
    }

    [Fact]
    public async Task Agreement_WhenConfiguredActorIsNotHuman_ReportsActorTypeAndCorrection()
    {
        var actorId = Guid.Parse("55555555-5555-4555-8555-555555555555");
        using var factory = new ApiFactory(browserActorId: actorId.ToString("D"));
        using var client = factory.CreateClient();
        await AddAgentActorAsync(factory, actorId);
        var id = await CreatePlanAsync(client);

        using var request = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":1}""", "\"1\"", "browser");
        using var response = await client.SendAsync(request);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("configured_actor_not_human", problem.RootElement.GetProperty("code").GetString());
        Assert.Contains("not a Human", problem.RootElement.GetProperty("detail").GetString());
        Assert.Contains("PUT /api/work-actors/browser", problem.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Agreement_WhenConfiguredActorIsInactive_ReportsActorStatusAndCorrection()
    {
        var actorId = Guid.Parse("66666666-6666-4666-8666-666666666666");
        using var factory = new ApiFactory(browserActorId: actorId.ToString("D"));
        using var client = factory.CreateClient();
        await AddInactiveHumanActorAsync(factory, actorId);
        var id = await CreatePlanAsync(client);

        using var request = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":1}""", "\"1\"", "browser");
        using var response = await client.SendAsync(request);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("configured_actor_inactive", problem.RootElement.GetProperty("code").GetString());
        Assert.Contains("inactive", problem.RootElement.GetProperty("detail").GetString());
        Assert.Contains("PUT /api/work-actors/browser", problem.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task List_ValidatesPagingAndPersistsAcrossHostRestart()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"plans-{Guid.NewGuid():N}.sqlite");
        Guid id;
        using (var factory = new ApiFactory(path, deleteDatabaseOnDispose: false))
        using (var client = factory.CreateClient())
        {
            id = await CreatePlanAsync(client);
            var abandonedId = await CreatePlanAsync(client);
            await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{abandonedId}/abandon",
                """{"expectedRevision":1}""", 1);
            using var invalidPage = await client.GetAsync($"{Root}?page=0");
            await AssertProblemAsync(invalidPage, HttpStatusCode.BadRequest, "invalid_request");
            using var invalidStatus = await client.GetAsync($"{Root}?status=invalid");
            await AssertProblemAsync(invalidStatus, HttpStatusCode.BadRequest, "invalid_request");
            using var repeatedPage = await client.GetAsync($"{Root}?page=1&page=2");
            await AssertProblemAsync(repeatedPage, HttpStatusCode.BadRequest, "invalid_request");
            using var filtered = await client.GetAsync($"{Root}?status=abandoned");
            using var filteredJson = await JsonDocument.ParseAsync(await filtered.Content.ReadAsStreamAsync());
            Assert.Equal(1, filteredJson.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(abandonedId, filteredJson.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        using (var reopened = new ApiFactory(path))
        using (var client = reopened.CreateClient())
        {
            using var read = await client.GetAsync($"{Root}/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var list = await client.GetAsync($"{Root}?page=1&pageSize=1");
            using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
            Assert.Equal(2, listJson.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(2, listJson.RootElement.GetProperty("totalPages").GetInt32());
            Assert.Equal(1, listJson.RootElement.GetProperty("items").GetArrayLength());
        }
    }

    [Fact]
    public async Task ConcurrentLifecycleMutations_AllowOnlyOneAggregateVersionCommit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        using var close = Mutation(HttpMethod.Post, $"{Root}/{id}/close", """{"expectedRevision":1}""", "\"1\"");
        using var abandon = Mutation(HttpMethod.Post, $"{Root}/{id}/abandon", """{"expectedRevision":1}""", "\"1\"");

        var results = await Task.WhenAll(client.SendAsync(close), client.SendAsync(abandon));

        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        foreach (var response in results)
            response.Dispose();
    }

    [Fact]
    public async Task Agreement_RequiresAnExistingConfiguredHumanActor()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        using var agree = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":1}""", "\"1\"", "browser");

        using var response = await client.SendAsync(agree);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "configured_actor_missing");
        var plan = await ReadPlanAsync(client, id);
        Assert.Equal("draft", plan.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, plan.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task OpenApi_DescribesPlanLocationsEtagsAndMutationPreconditions()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var paths = document.RootElement.GetProperty("paths");
        var create = paths.GetProperty(Root).GetProperty("post");
        Assert.True(create.GetProperty("responses").GetProperty("201")
            .GetProperty("headers").TryGetProperty("Location", out _));
        var get = paths.GetProperty($"{Root}/{{id}}").GetProperty("get");
        Assert.True(get.GetProperty("responses").GetProperty("200")
            .GetProperty("headers").TryGetProperty("ETag", out _));
        var update = paths.GetProperty($"{Root}/{{id}}/title").GetProperty("put");
        var ifMatch = Assert.Single(update.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match");
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        var updateResponses = update.GetProperty("responses");
        Assert.True(updateResponses.TryGetProperty("428", out _));
        Assert.True(updateResponses.TryGetProperty("412", out _));
    }

    [Fact]
    public async Task OpenApi_DescribesEachPlanMutationRequestBody()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        var cases = new (string Path, string Method, string[] Properties)[]
        {
            ($"{Root}/{{id}}/title", "put", ["title", "expectedRevision"]),
            ($"{Root}/{{id}}/body", "put", ["body", "expectedRevision"]),
            ($"{Root}/{{id}}/checklist", "post", ["text", "expectedRevision"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}", "put", ["text", "expectedRevision"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}", "delete", ["expectedRevision"]),
            ($"{Root}/{{id}}/checklist/order", "put", ["itemIds", "expectedRevision"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}/checked", "put", ["isChecked", "expectedRevision"]),
            ($"{Root}/{{id}}/agreement", "post", ["expectedRevision"]),
            ($"{Root}/{{id}}/withdrawal", "post", ["expectedRevision"]),
            ($"{Root}/{{id}}/close", "post", ["expectedRevision"]),
            ($"{Root}/{{id}}/abandon", "post", ["expectedRevision"])
        };
        var schemaNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, method, properties) in cases)
        {
            var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
            var schemaRef = operation.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!;
            var schemaName = schemaRef.Split('/').Last();
            Assert.True(schemaNames.Add(schemaName), $"OpenAPI request schema '{schemaName}' is reused.");
            var actualProperties = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(schemaName).GetProperty("properties").EnumerateObject()
                .Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(properties.Order(StringComparer.Ordinal), actualProperties);
        }
    }

    private static async Task<Guid> CreatePlanAsync(HttpClient client)
    {
        using var request = Mutation(HttpMethod.Post, Root, """{"title":"Plan","body":""}""");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task SendMutationAsync(
        HttpClient client, HttpMethod method, string path, string body, int version, string clientType = "agent")
    {
        using var request = Mutation(method, path, body, $"\"{version}\"", clientType);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonDocument> ReadPlanAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"{Root}/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    private static HttpRequestMessage Mutation(
        HttpMethod method, string path, string body, string? version = null, string clientType = "agent")
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", clientType);
        request.Headers.Add("Origin", "http://localhost");
        if (version is not null)
            request.Headers.TryAddWithoutValidation("If-Match", version);
        return request;
    }

    private static async Task AddBrowserActorAsync(ApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var actor = WorkActor.New(new WorkActorId(BrowserActorId), WorkActorKind.Human,
            "Browser", null, 1, true).Value!;
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            Task.FromResult(services.GetRequiredService<IStore<WorkActor, WorkActorId>>().Add(actor)));
        Assert.True(result.IsSuccess);
        Assert.Empty(await services.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    private static async Task AddAgentActorAsync(ApiFactory factory, Guid actorId)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var profileId = new AgentProfileId(Guid.Parse("77777777-7777-4777-8777-777777777777"));
        var profile = AgentProfile.New(profileId, "Agent", "Provider", "Model").Value!;
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Agent,
            "Agent", profileId, 1, true).Value!;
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
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IStore<WorkActor, WorkActorId>>();
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Human,
            "Inactive", null, 1, true).Value!;
        var added = await services.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(_ => Task.FromResult(store.Add(actor)));
        Assert.True(added.IsSuccess);

        var deactivated = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async cancellationToken =>
        {
            var loaded = await store.LoadAsync(new WorkActorId(actorId), cancellationToken);
            if (!loaded.IsSuccessGetValue(out var current))
                return loaded.Error.ToFailureResult<Unit>();
            var changed = current.Deactivate(new Cylon.Domain.MutationContext(
                new WorkActorId(BrowserActorId), DateTimeOffset.UtcNow));
            if (!changed.IsSuccessGetValue(out var deactivation))
                return changed.Error.ToFailureResult<Unit>();
            return await store.SaveAsync(deactivation.Item1, cancellationToken);
        });
        Assert.True(deactivated.IsSuccess);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
}
