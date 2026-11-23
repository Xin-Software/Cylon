using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cylon.Application.Auditing;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkReviews;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class WorkItemApiTests
{
    private const string Root = "/api/work-items";

    [Theory]
    [InlineData("")]
    [InlineData(",\"difficulty\":null")]
    [InlineData(",\"difficulty\":\"extreme\"")]
    [InlineData(",\"difficulty\":10")]
    public async Task Create_AsAgentWithMissingOrInvalidDifficulty_RejectsWithoutWrites(string property)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var body = """
            {"title":"Unrated item","description":"An agent created this item","kind":"general","attribution":{"kind":"agent"}
            """ + property + "}";
        using var create = Mutation(HttpMethod.Post, Root, body, includeVersion: false);

        using var response = await client.SendAsync(create);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Theory]
    [InlineData("agent", "low")]
    [InlineData("agent", "medium")]
    [InlineData("agent", "high")]
    [InlineData("agent", "veryHigh")]
    [InlineData("human", "medium")]
    [InlineData("human", null)]
    public async Task ReopenedHost_ReturnsDifficultyInListAndDetail(string callerKind, string? difficulty)
    {
        var databasePath = Path.Combine(AppContext.BaseDirectory, $"persistent-{Guid.NewGuid():N}.sqlite");
        Guid id;
        try
        {
            using (var firstFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
            using (var firstClient = firstFactory.CreateClient())
            {
                var body = new JsonObject
                {
                    ["title"] = "Difficulty item",
                    ["description"] = "A work item with optional difficulty",
                    ["kind"] = "general",
                    ["attribution"] = new JsonObject { ["kind"] = callerKind }
                };
                if (difficulty is not null)
                    body["difficulty"] = difficulty;
                using var create = Mutation(HttpMethod.Post, Root, body.ToJsonString(), includeVersion: false);
                using var response = await firstClient.SendAsync(create);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                id = await ReadResponseIdAsync(response);
            }

            using var reopenedFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var reopenedClient = reopenedFactory.CreateClient();
            using var read = await reopenedClient.GetAsync($"{Root}/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
            Assert.Equal(difficulty, item.RootElement.GetProperty("difficulty").GetString());
            using var list = await reopenedClient.GetAsync(Root);
            using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
            Assert.Equal(difficulty, Assert.Single(page.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("difficulty").GetString());
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"planId\":null", null)]
    [InlineData(",\"planId\":\"11111111-1111-4111-8111-111111111111\"", "11111111-1111-4111-8111-111111111111")]
    public async Task Create_WithOptionalPlanId_PreservesIdentityInReadsAndAudit(string planProperty, string? value)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var body = """{"title":"Plan item","description":"An optional plan","kind":"general" """
            + planProperty + "}";
        var expectedPlanId = value is null ? (Guid?)null : Guid.Parse(value);

        using var create = Mutation(HttpMethod.Post, Root, body, includeVersion: false);
        using var created = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = await ReadResponseIdAsync(created);
        using var read = await client.GetAsync($"{Root}/{id}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(expectedPlanId, item.RootElement.GetProperty("planId").Deserialize<Guid?>());
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(expectedPlanId, Assert.Single(page.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("planId").Deserialize<Guid?>());
        using var scope = factory.Services.CreateScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        using var audit = JsonDocument.Parse(entry.SerializedPayload);
        var planId = audit.RootElement.GetProperty("PlanId");
        Assert.Equal(expectedPlanId, planId.ValueKind == JsonValueKind.Null
            ? null
            : planId.GetProperty("Value").GetGuid());
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    public async Task Create_WithInvalidPlanId_RejectsWithoutWrites(string planId)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = Mutation(HttpMethod.Post, Root, $$"""
            {"title":"Rejected","description":"An invalid plan","kind":"general","planId":"{{planId}}"}
            """, includeVersion: false);

        using var response = await client.SendAsync(create);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task CreateAndRead_ReturnsLocationEtagAndStringEnums()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, """
            {"title":"First item","description":"An API item","kind":"general"}
            """, includeVersion: false);
        using var created = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        Assert.Equal($"{Root}/{id}", created.Headers.Location?.OriginalString);

        using var read = await client.GetAsync($"{Root}/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal("backlog", item.RootElement.GetProperty("status").GetString());
        Assert.Equal("general", item.RootElement.GetProperty("kind").GetString());
        Assert.Equal(id, item.RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Create_UsesCallerClaimWithoutClientHeaderOrConfiguredActors()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, """
            {"title":"Caller item","description":"An attributed item","kind":"general","difficulty":"low",
             "createdAt":"2000-01-01T00:00:00Z","updatedAt":"2000-01-01T00:00:00Z",
             "attribution":{"kind":"agent","label":"copilot"}}
            """, includeVersion: false, includeClientLabel: false);
        using var response = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = await ReadResponseIdAsync(response);
        using var read = await client.GetAsync($"{Root}/{id}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        var createdAt = item.RootElement.GetProperty("createdAt").GetDateTimeOffset();
        Assert.True(createdAt > DateTimeOffset.Parse("2000-01-01T00:00:00Z"));
        using var scope = factory.Services.CreateScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Null(entry.ActorId);
        Assert.Equal("Agent", entry.Attribution.Kind.ToString());
        Assert.Equal("copilot", entry.Attribution.Label);
        Assert.Equal("Caller", entry.Attribution.Source.ToString());
        Assert.Equal(createdAt, entry.OccurredAtUtc);
        using var audit = JsonDocument.Parse(entry.SerializedPayload);
        Assert.Equal(10, audit.RootElement.GetProperty("Difficulty").GetInt32());
    }

    [Fact]
    public async Task Create_AllowsCallerClaimWithoutOptionalLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, """
            {"title":"Unlabelled caller","description":"A valid minimal claim","kind":"general",
             "attribution":{"kind":"human"}}
            """, includeVersion: false);
        using var response = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Equal("Human", entry.Attribution.Kind.ToString());
        Assert.Null(entry.Attribution.Label);
        Assert.Equal("Caller", entry.Attribution.Source.ToString());
        Assert.Null(entry.ActorId);
    }

    [Theory]
    [InlineData("""{"title":"Rejected","description":"No claim","kind":"general"}""")]
    [InlineData("""{"title":"Rejected","description":"Null claim","kind":"general","attribution":null}""")]
    [InlineData("""{"title":"Rejected","description":"Empty claim","kind":"general","attribution":{}}""")]
    [InlineData("""{"title":"Rejected","description":"Missing kind","kind":"general","attribution":{"label":"caller"}}""")]
    [InlineData("""{"title":"Rejected","description":"Null kind","kind":"general","attribution":{"kind":null}}""")]
    [InlineData("""{"title":"Rejected","description":"Numeric kind","kind":"general","attribution":{"kind":10}}""")]
    [InlineData("""{"title":"Rejected","description":"Blank kind","kind":"general","attribution":{"kind":" "}}""")]
    [InlineData("""{"title":"Rejected","description":"Invalid kind","kind":"general","attribution":{"kind":"AGENT"}}""")]
    [InlineData("""{"title":"Rejected","description":"Invalid label","kind":"general","attribution":{"kind":"agent","label":" "}}""")]
    [InlineData("""{"title":"Rejected","description":"Null label","kind":"general","attribution":{"kind":"agent","label":null}}""")]
    [InlineData("""{"title":"Rejected","description":"Numeric label","kind":"general","attribution":{"kind":"agent","label":10}}""")]
    public async Task Create_RejectsMissingOrInvalidCallerClaimsWithoutWrites(string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, body, includeVersion: false, includeAttribution: false);
        using var response = await client.SendAsync(create);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task OrdinaryWorkItemWrites_RejectInvalidAndObsoleteAttributionWithoutWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var existingId = await CreateItemAsync(client);
        var operations = new (HttpMethod Method, string Path, string Body)[]
        {
            (HttpMethod.Post, Root, """{"title":"Rejected","description":"Invalid claim","kind":"general"}"""),
            (HttpMethod.Post, $"{Root}/{existingId}/ready", "{}"),
            (HttpMethod.Post, $"{Root}/{existingId}/unblock", "{}"),
            (HttpMethod.Post, $"{Root}/{existingId}/cancel", """{"reason":"Not needed"}"""),
            (HttpMethod.Put, $"{Root}/{existingId}/dependencies", """{"dependencies":[]}"""),
            (HttpMethod.Put, $"{Root}/{existingId}/verification-criteria", """{"verificationCriteria":[]}"""),
            (HttpMethod.Post, $"{Root}/{existingId}/decomposition", """{"children":[]}""")
        };
        var obsoleteFields = new[] { "actorId", "executorId", "reviewerId", "agreedBy" };

        foreach (var operation in operations)
        {
            using var missingClaim = await SendWithClaimAsync(operation, null, null);
            await AssertProblemAsync(missingClaim, HttpStatusCode.BadRequest, "invalid_attribution");

            using var invalidClaim = await SendWithClaimAsync(
                operation,
                """{"kind":"AGENT"}""",
                null);
            await AssertProblemAsync(invalidClaim, HttpStatusCode.BadRequest, "invalid_attribution");

            foreach (var obsoleteField in obsoleteFields)
            {
                using var legacyClaim = await SendWithClaimAsync(
                    operation,
                    "null",
                    obsoleteField);
                await AssertProblemAsync(legacyClaim, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
            }
        }

        using var read = await client.GetAsync($"{Root}/{existingId}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(1, item.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("backlog", item.RootElement.GetProperty("status").GetString());
        using var auditScope = factory.Services.CreateScope();
        Assert.Single(await auditScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());

        async Task<HttpResponseMessage> SendWithClaimAsync(
            (HttpMethod Method, string Path, string Body) operation,
            string? attribution,
            string? obsoleteField)
        {
            var body = JsonNode.Parse(operation.Body)!.AsObject();
            if (attribution is not null)
                body["attribution"] = JsonNode.Parse(attribution);
            if (obsoleteField is not null)
                body[obsoleteField] = "11111111-1111-4111-8111-111111111111";
            using var request = Mutation(
                operation.Method,
                operation.Path,
                body.ToJsonString(),
                "\"1\"",
                includeVersion: operation.Path != Root,
                includeClientLabel: true,
                includeAttribution: false);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public async Task Create_RejectsObsoleteActorFieldsBeforeCallerClaimValidation()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, """
            {"title":"Rejected","description":"Legacy actor field","kind":"general",
             "actorId":"11111111-1111-4111-8111-111111111111","attribution":null}
            """, includeVersion: false);
        using var response = await client.SendAsync(create);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task List_ReturnsPagedShapeAndAppliesFilters()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var generalId = await CreateItemAsync(client, "General", "general");
        await CreateItemAsync(client, "Discovery", "discovery");
        await CreateItemAsync(client, "Another", "general");

        using var firstPage = await client.GetAsync($"{Root}?page=1&pageSize=2");
        using var firstJson = await JsonDocument.ParseAsync(await firstPage.Content.ReadAsStreamAsync());
        Assert.Equal(2, firstJson.RootElement.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, firstJson.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, firstJson.RootElement.GetProperty("totalPages").GetInt32());

        using var secondPage = await client.GetAsync($"{Root}?page=2&pageSize=2");
        using var secondJson = await JsonDocument.ParseAsync(await secondPage.Content.ReadAsStreamAsync());
        Assert.Single(secondJson.RootElement.GetProperty("items").EnumerateArray());

        using var filtered = await client.GetAsync($"{Root}?kind=general");
        using var filteredJson = await JsonDocument.ParseAsync(await filtered.Content.ReadAsStreamAsync());
        var filteredItems = filteredJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, filteredItems.Length);
        Assert.Contains(filteredItems, item => item.GetProperty("id").GetGuid() == generalId);
        Assert.All(filteredItems, item => Assert.Equal("general", item.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task List_RejectsInvalidPageValues()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var invalidPage = await client.GetAsync($"{Root}?page=0");
        await AssertProblemAsync(invalidPage, HttpStatusCode.BadRequest, "invalid_request");

        using var oversizedPage = await client.GetAsync($"{Root}?pageSize=101");
        await AssertProblemAsync(oversizedPage, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task List_FiltersByStatusAndParentAndOrdersByNewestFirst()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var rootId = await CreateItemAsync(client, "Root");
        var referenceId = Guid.NewGuid();

        using var ready = Mutation(HttpMethod.Post, $"{Root}/{rootId}/ready", "{}", "\"1\"");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        using var decomposition = Mutation(HttpMethod.Post, $"{Root}/{rootId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{referenceId}}","parentId":"{{rootId}}","title":"Child",
            "description":"A child item","kind":"general","difficulty":"low","dependencies":[],"verificationCriteria":[]}]}
            """, "\"2\"");
        using var decompositionResponse = await client.SendAsync(decomposition);
        Assert.Equal(HttpStatusCode.OK, decompositionResponse.StatusCode);
        using var childIds = await JsonDocument.ParseAsync(await decompositionResponse.Content.ReadAsStreamAsync());
        var childId = childIds.RootElement.GetProperty("ids")[0].GetGuid();

        using var byStatus = await client.GetAsync($"{Root}?status=ready");
        using var statusJson = await JsonDocument.ParseAsync(await byStatus.Content.ReadAsStreamAsync());
        Assert.Contains(
            statusJson.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == rootId);

        using var byParent = await client.GetAsync($"{Root}?parentId={rootId}");
        using var parentJson = await JsonDocument.ParseAsync(await byParent.Content.ReadAsStreamAsync());
        var children = parentJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Single(children);
        Assert.Equal(childId, children[0].GetProperty("id").GetGuid());

        using var ordered = await client.GetAsync(Root);
        using var orderedJson = await JsonDocument.ParseAsync(await ordered.Content.ReadAsStreamAsync());
        var items = orderedJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        for (var index = 1; index < items.Length; index++)
        {
            var previousCreated = items[index - 1].GetProperty("createdAt").GetDateTimeOffset();
            var currentCreated = items[index].GetProperty("createdAt").GetDateTimeOffset();
            Assert.True(previousCreated >= currentCreated);
        }
    }

    [Fact]
    public async Task Mutations_RequireAndValidateIfMatch()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var missing = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", includeVersion: false);
        using var missingResponse = await client.SendAsync(missing);
        await AssertProblemAsync(missingResponse, HttpStatusCode.PreconditionRequired, "precondition_required");

        foreach (var tag in new[]
                 {
                     "*", "W/\"1\"", "1", "\"0\"", "\"01\"", "\"a\"", "\"1\", \"2\"",
                     "\"2147483648\"", "\"9999999999999999999999999999999999999999\""
                 })
        {
            using var invalid = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", tag);
            using var response = await client.SendAsync(invalid);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_precondition");
        }

        using var maxVersion = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2147483647\"");
        using var maxVersionResponse = await client.SendAsync(maxVersion);
        await AssertProblemAsync(maxVersionResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        using var stale = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2\"");
        using var staleResponse = await client.SendAsync(stale);
        await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");
    }

    [Fact]
    public async Task Ready_NoOpDoesNotCreateAnotherAuditEntry()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var first = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"1\"");
        using var firstResponse = await client.SendAsync(first);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        using var second = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2\"");
        using var secondResponse = await client.SendAsync(second);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal(id, await ReadResponseIdAsync(secondResponse));

        using var scope = factory.Services.CreateScope();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        Assert.Equal(2, (await auditLog.ReadAllAsync()).Count);
    }

    [Fact]
    public async Task Cancel_MapsDomainValidationWithoutLeakingMessages()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var cancel = Mutation(HttpMethod.Post, $"{Root}/{id}/cancel", """{"reason":" "}""", "\"1\"");
        using var response = await client.SendAsync(cancel);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task Cancel_WithReasonReturnsIdentifier()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var cancel = Mutation(HttpMethod.Post, $"{Root}/{id}/cancel", """{"reason":"No longer needed"}""", "\"1\"");
        using var response = await client.SendAsync(cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, await ReadResponseIdAsync(response));
    }

    [Fact]
    public async Task Dependencies_ReplacesCollectionAndReturnsIdentifier()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        var dependencyId = await CreateItemAsync(client, "Prerequisite");

        using var set = Mutation(HttpMethod.Put, $"{Root}/{itemId}/dependencies",
            $$"""{"dependencies":["{{dependencyId}}"]}""", "\"1\"");
        using var response = await client.SendAsync(set);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(itemId, await ReadResponseIdAsync(response));
        using var read = await client.GetAsync($"{Root}/{itemId}");
        using var json = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(dependencyId, json.RootElement.GetProperty("dependencies")[0].GetGuid());
    }

    [Fact]
    public async Task VerificationCriteria_RejectsIntegerEnumsAndAcceptsStrings()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);
        var criterionId = Guid.NewGuid();

        using var numeric = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"Check","verificationMethod":10}]}""",
            "\"1\"");
        using var numericResponse = await client.SendAsync(numeric);
        await AssertProblemAsync(numericResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var nullCriterion = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            """{"verificationCriteria":[null]}""", "\"1\"");
        using var nullCriterionResponse = await client.SendAsync(nullCriterion);
        await AssertProblemAsync(nullCriterionResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var set = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"Check","verificationMethod":"manual"}]}""",
            "\"1\"");
        using var response = await client.SendAsync(set);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var read = await client.GetAsync($"{Root}/{id}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        var criterion = Assert.Single(item.RootElement.GetProperty("verificationCriteria").EnumerateArray());
        Assert.Equal(criterionId, criterion.GetProperty("id").GetGuid());
        Assert.Equal("manual", criterion.GetProperty("verificationMethod").GetString());
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(item.RootElement.GetRawText(),
            Assert.Single(page.RootElement.GetProperty("items").EnumerateArray()).GetRawText());
    }

    [Fact]
    public async Task Decomposition_ReturnsGeneratedChildIds()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client);
        var referenceId = Guid.NewGuid();

        using var decompose = Mutation(HttpMethod.Post, $"{Root}/{parentId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{referenceId}}","parentId":"{{parentId}}","title":"Child",
            "description":"A child item","kind":"general","dependencies":[],"verificationCriteria":[]}]}
            """, "\"1\"", callerKind: "human");
        using var response = await client.SendAsync(decompose);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var childIds = json.RootElement.GetProperty("ids").EnumerateArray().Select(value => value.GetGuid()).ToArray();
        var childId = Assert.Single(childIds);
        Assert.NotEqual(referenceId, childId);

        using var child = await client.GetAsync($"{Root}/{childId}");
        Assert.Equal(HttpStatusCode.OK, child.StatusCode);
        using var childJson = await JsonDocument.ParseAsync(await child.Content.ReadAsStreamAsync());
        Assert.Equal(JsonValueKind.Null, childJson.RootElement.GetProperty("difficulty").ValueKind);
    }

    [Fact]
    public async Task UnsafeApiRequests_RequireOneMatchingOriginRegardlessOfClientLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClientWithoutOrigin();

        using var missingWithoutLabel = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, includeClientLabel: false);
        using var missingWithoutLabelResponse = await client.SendAsync(missingWithoutLabel);
        await AssertProblemAsync(missingWithoutLabelResponse, HttpStatusCode.BadRequest, "same_origin_required");

        foreach (var clientLabel in new[] { "browser", "agent", "forged" })
        {
            using var missingOrigin = Mutation(
                HttpMethod.Post,
                "/api/missing",
                "{}",
                includeVersion: false,
                origin: null,
                clientLabel: clientLabel);
            using var missingOriginResponse = await client.SendAsync(missingOrigin);
            await AssertProblemAsync(missingOriginResponse, HttpStatusCode.BadRequest, "same_origin_required");
        }

        using var duplicateOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, clientLabel: "agent");
        duplicateOrigin.Headers.TryAddWithoutValidation(
            "Origin",
            new[] { "http://localhost", "http://localhost" });
        using var duplicateOriginResponse = await client.SendAsync(duplicateOrigin);
        await AssertProblemAsync(duplicateOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var malformedOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: "not-an-origin");
        using var malformedOriginResponse = await client.SendAsync(malformedOrigin);
        await AssertProblemAsync(malformedOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var nonmatchingOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: "https://evil.example");
        using var nonmatchingOriginResponse = await client.SendAsync(nonmatchingOrigin);
        await AssertProblemAsync(nonmatchingOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var matchingOriginWithoutLabel = Mutation(
            HttpMethod.Post,
            "/api/knowledge/search",
            """{"text":"_baseVersion","mode":"literal","pageSize":10}""",
            includeVersion: false,
            includeClientLabel: false);
        using var matchingOriginResponse = await client.SendAsync(matchingOriginWithoutLabel);
        Assert.Equal(HttpStatusCode.OK, matchingOriginResponse.StatusCode);
    }

    [Fact]
    public async Task Mutations_UseCallerAuditAttribution()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var ready = Mutation(
            HttpMethod.Post,
            $"{Root}/{id}/ready",
            "{}",
            "\"1\"",
            callerKind: "human",
            callerLabel: "operator");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        using var scope = factory.Services.CreateScope();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var entries = await auditLog.ReadAllAsync();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Null(entry.ActorId));
        Assert.Equal("agent", entries[0].Attribution.Kind.ToString().ToLowerInvariant());
        Assert.Equal("api test", entries[0].Attribution.Label);
        Assert.Equal("human", entries[1].Attribution.Kind.ToString().ToLowerInvariant());
        Assert.Equal("operator", entries[1].Attribution.Label);
        Assert.All(entries, entry => Assert.Equal("Caller", entry.Attribution.Source.ToString()));
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task OrdinaryWorkItemWrites_UseCallerClaimsForEveryEventAndChild(string callerKind)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var parentId = await CreateItemAsync(client, "Parent", callerKind: callerKind, callerLabel: "work caller");
        var dependencyId = await CreateItemAsync(client, "Dependency", callerKind: callerKind, callerLabel: "work caller");

        using var ready = Mutation(
            HttpMethod.Post,
            $"{Root}/{parentId}/ready",
            "{}",
            "\"1\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        using var dependencies = Mutation(
            HttpMethod.Put,
            $"{Root}/{parentId}/dependencies",
            $$"""{"dependencies":["{{dependencyId}}"]}""",
            "\"2\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var dependenciesResponse = await client.SendAsync(dependencies);
        Assert.Equal(HttpStatusCode.OK, dependenciesResponse.StatusCode);

        var criterionId = Guid.NewGuid();
        using var criteria = Mutation(
            HttpMethod.Put,
            $"{Root}/{parentId}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"Verify the result","verificationMethod":"manual"}]}""",
            "\"3\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var criteriaResponse = await client.SendAsync(criteria);
        Assert.Equal(HttpStatusCode.OK, criteriaResponse.StatusCode);

        var childReference = Guid.NewGuid();
        using var decomposition = Mutation(
            HttpMethod.Post,
            $"{Root}/{parentId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{childReference}}","parentId":"{{parentId}}","title":"Child",
            "description":"A caller-attributed child","kind":"general","difficulty":"low","dependencies":[],"verificationCriteria":[]}]}
            """,
            "\"4\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var decompositionResponse = await client.SendAsync(decomposition);
        Assert.Equal(HttpStatusCode.OK, decompositionResponse.StatusCode);

        using var cancel = Mutation(
            HttpMethod.Post,
            $"{Root}/{parentId}/cancel",
            """{"reason":"No longer needed"}""",
            "\"5\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var cancelResponse = await client.SendAsync(cancel);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);

        var blockedId = await CreateItemAsync(client, "Blocked", callerKind: callerKind, callerLabel: "work caller");
        using var blockedReady = Mutation(
            HttpMethod.Post,
            $"{Root}/{blockedId}/ready",
            "{}",
            "\"1\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var blockedReadyResponse = await client.SendAsync(blockedReady);
        Assert.Equal(HttpStatusCode.OK, blockedReadyResponse.StatusCode);

        var callerAttribution = new Cylon.Application.Contracts.CallerAttribution(
            callerKind == "human"
                ? Cylon.Application.Contracts.AttributionKind.Human
                : Cylon.Application.Contracts.AttributionKind.Agent,
            "work caller",
            Cylon.Application.Contracts.AttributionSource.Caller);
        var mutationContext = Cylon.Application.Contracts.MutationContext.ForCaller(
            callerAttribution,
            DateTimeOffset.UtcNow);
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var started = await commands.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new StartWorkExecutionCommand(
                    blockedId,
                    callerKind == "agent" ? "test-provider" : null,
                    callerKind == "agent" ? "test-model" : null,
                    mutationContext,
                    2));
            Assert.True(started.IsSuccessGetValue(out var execution));

            var completed = await commands.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new CompleteWorkExecutionCommand(
                    blockedId,
                    execution.Id,
                    WorkExecutionOutcome.Failed,
                    "A blocker remains",
                    mutationContext with { Now = DateTimeOffset.UtcNow },
                    3));
            Assert.True(completed.IsSuccessGetValue(out _));

            var reviewed = await commands.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
                new RecordFailedWorkReviewCommand(
                    blockedId,
                    execution.Id,
                    WorkRecoveryDecision.Unresolved,
                    "A dependency is unavailable",
                    "Restore the dependency",
                    "The work remains blocked",
                    mutationContext with { Now = DateTimeOffset.UtcNow },
                    4));
            Assert.True(reviewed.IsSuccessGetValue(out _));
        }

        using var unblock = Mutation(
            HttpMethod.Post,
            $"{Root}/{blockedId}/unblock",
            "{}",
            "\"5\"",
            callerKind: callerKind,
            callerLabel: "work caller");
        using var unblockResponse = await client.SendAsync(unblock);
        Assert.Equal(HttpStatusCode.OK, unblockResponse.StatusCode);

        using var auditScope = factory.Services.CreateScope();
        var auditEntries = await auditScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync();
        var ordinaryEventTypes = new[]
        {
            ".WorkItemCreated",
            ".WorkItemMarkedReady",
            ".WorkItemDependenciesChanged",
            ".WorkItemVerificationCriteriaChanged",
            ".WorkItemDecomposed",
            ".WorkItemCancelled",
            ".WorkItemUnblocked"
        };
        var callerEntries = auditEntries
            .Where(entry => ordinaryEventTypes.Any(eventType => entry.EventType.EndsWith(eventType, StringComparison.Ordinal)))
            .ToArray();
        Assert.Equal(11, callerEntries.Length);
        Assert.Equal(4, callerEntries.Count(entry => entry.EventType.EndsWith(".WorkItemCreated", StringComparison.Ordinal)));
        Assert.All(callerEntries, entry =>
        {
            Assert.Null(entry.ActorId);
            Assert.Equal(callerKind, entry.Attribution.Kind.ToString().ToLowerInvariant());
            Assert.Equal("work caller", entry.Attribution.Label);
            Assert.Equal("Caller", entry.Attribution.Source.ToString());
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forged")]
    public async Task AuditedMutation_RejectsMissingCallerAttributionRegardlessOfClientLabel(string? clientLabel)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var request = Mutation(
            HttpMethod.Post,
            Root,
            """{"title":"Rejected item","description":"No legacy label","kind":"general"}""",
            includeVersion: false,
            clientLabel: clientLabel ?? string.Empty,
            includeClientLabel: clientLabel is not null,
            includeAttribution: false);
        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task Mutations_RequireJsonContentTypeWithoutClientLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var form = new HttpRequestMessage(HttpMethod.Post, "/api/missing")
        {
            Content = new StringContent("field=value", Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        using var formResponse = await client.SendAsync(form);
        await AssertProblemAsync(formResponse, HttpStatusCode.UnsupportedMediaType, "json_required");
    }

    [Theory]
    [InlineData("ASPNETCORE_URLS", "http://0.0.0.0:5290", "HTTP loopback URLs")]
    [InlineData("Kestrel__Endpoints__External__Url", "http://0.0.0.0:5291", "Kestrel endpoint overrides")]
    public void HostConfiguration_RejectsNonLoopbackListeners(string key, string value, string error)
    {
        var oldValue = System.Environment.GetEnvironmentVariable(key);
        try
        {
            System.Environment.SetEnvironmentVariable(key, value);
            using var factory = new ApiFactory();
            var exception = Record.Exception(() => factory.CreateClient());
            Assert.NotNull(exception);
            Assert.Contains(error, exception.ToString());
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(key, oldValue);
        }
    }

    [Fact]
    public async Task Requests_RejectUntrustedHostsMalformedJsonAndUnknownRoutes()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var untrustedHost = new HttpRequestMessage(HttpMethod.Get, Root);
        untrustedHost.Headers.Host = "rebind.example";
        untrustedHost.Headers.TryAddWithoutValidation("X-Cylon-Client", "agent");
        using var hostResponse = await client.SendAsync(untrustedHost);
        await AssertProblemAsync(hostResponse, HttpStatusCode.BadRequest, "invalid_host");

        using var untrustedMutation = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, clientLabel: "browser");
        untrustedMutation.Headers.Host = "rebind.example";
        using var untrustedMutationResponse = await client.SendAsync(untrustedMutation);
        await AssertProblemAsync(untrustedMutationResponse, HttpStatusCode.BadRequest, "invalid_host");

        using var malformed = Mutation(HttpMethod.Post, Root, "{", includeVersion: false);
        using var malformedResponse = await client.SendAsync(malformed);
        await AssertProblemAsync(malformedResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var missingRoute = await client.GetAsync("/missing");
        await AssertProblemAsync(missingRoute, HttpStatusCode.NotFound, "not_found");

        using var invalidId = await client.GetAsync($"{Root}/not-a-guid");
        await AssertProblemAsync(invalidId, HttpStatusCode.BadRequest, "invalid_request");

        using var missingItem = await client.GetAsync($"{Root}/{Guid.NewGuid()}");
        await AssertProblemAsync(missingItem, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Api_UsesStringOnlyEnumsAndReturnsProblemDetailsForInvalidJson()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var invalidEnum = Mutation(HttpMethod.Post, Root,
            """{"title":"Item","description":"Description","kind":10}""", includeVersion: false);
        using var invalidEnumResponse = await client.SendAsync(invalidEnum);
        await AssertProblemAsync(invalidEnumResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var invalidBody = Mutation(HttpMethod.Post, Root, """{"title":"Item"}""", includeVersion: false);
        using var invalidBodyResponse = await client.SendAsync(invalidBody);
        await AssertProblemAsync(invalidBodyResponse, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task OpenApi_IsAvailableInProductionAndDescribesErrorsAndPreconditions()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var routes = document.RootElement.GetProperty("paths");
        var create = routes.GetProperty(Root).GetProperty("post");
        var createParameters = create.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.DoesNotContain(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client");
        Assert.Contains(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "Origin"
            && parameter.GetProperty("required").GetBoolean());
        Assert.DoesNotContain(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "If-Match");
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var createBodySchema = ResolveSchema(
            create.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema"),
            schemas);
        Assert.Contains("attribution",
            createBodySchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        var attributionSchema = ResolveSchema(
            createBodySchema.GetProperty("properties").GetProperty("attribution"),
            schemas);
        Assert.True(attributionSchema.TryGetProperty("required", out var attributionRequired),
            attributionSchema.GetRawText());
        Assert.Contains("kind",
            attributionRequired.EnumerateArray().Select(value => value.GetString()));
        var ready = routes.GetProperty($"{Root}/{{id}}/ready").GetProperty("post");
        var parameters = ready.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.DoesNotContain(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client");
        Assert.Contains(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "Origin"
            && parameter.GetProperty("required").GetBoolean());
        var ifMatch = Assert.Single(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "If-Match"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
        var ifMatchPattern = ifMatch.GetProperty("schema").GetProperty("pattern").GetString()!;
        var matchesIfMatchPattern = new[]
        {
            Regex.IsMatch("\"1\"", ifMatchPattern),
            Regex.IsMatch("\"2147483647\"", ifMatchPattern),
            Regex.IsMatch("\"0\"", ifMatchPattern),
            Regex.IsMatch("\"01\"", ifMatchPattern),
            Regex.IsMatch("\"2147483648\"", ifMatchPattern),
            Regex.IsMatch("\"9999999999999999999999999999999999999999\"", ifMatchPattern),
            Regex.IsMatch("W/\"1\"", ifMatchPattern),
            Regex.IsMatch("*", ifMatchPattern),
            Regex.IsMatch("\"1\", \"2\"", ifMatchPattern)
        };
        Assert.Equal(
            new[] { true, true, false, false, false, false, false, false, false },
            matchesIfMatchPattern);
        var responses = ready.GetProperty("responses");
        Assert.True(responses.TryGetProperty("428", out _));
        Assert.True(responses.TryGetProperty("412", out _));
        Assert.True(responses.TryGetProperty("400", out _));
        var problemSchema = responses.GetProperty("412")
            .GetProperty("content")
            .GetProperty("application/problem+json")
            .GetProperty("schema")
            .GetProperty("$ref")
            .GetString()!;
        var schemaName = problemSchema.Split('/')[^1];
        var problemProperties = schemas
            .GetProperty(schemaName)
            .GetProperty("properties");
        Assert.True(problemProperties.TryGetProperty("code", out _));
        Assert.True(problemProperties.TryGetProperty("traceId", out _));
        var listParameters = routes.GetProperty(Root).GetProperty("get")
            .GetProperty("parameters").EnumerateArray().ToArray();
        var pageSize = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "pageSize");
        Assert.Equal(1, pageSize.GetProperty("schema").GetProperty("minimum").GetInt32());
        Assert.Equal(100, pageSize.GetProperty("schema").GetProperty("maximum").GetInt32());
        var page = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "page");
        Assert.Equal(1, page.GetProperty("schema").GetProperty("minimum").GetInt32());
        var status = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "status");
        Assert.Contains(
            status.GetProperty("schema").GetProperty("enum").EnumerateArray(),
            value => value.GetString() == "ready");
        Assert.True(routes.TryGetProperty(Root, out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/ready", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/cancel", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/dependencies", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/verification-criteria", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/decomposition", out _));
    }

    [Fact]
    public async Task ReopenedHost_RetainsItemsAndAuditEntries()
    {
        var databasePath = Path.Combine(AppContext.BaseDirectory, $"persistent-{Guid.NewGuid():N}.sqlite");
        Guid id;
        try
        {
            using (var firstFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
            using (var firstClient = firstFactory.CreateClient())
            {
                id = await CreateItemAsync(firstClient);
                using var firstScope = firstFactory.Services.CreateScope();
                var auditLog = firstScope.ServiceProvider.GetRequiredService<IAuditLog>();
                Assert.Single(await auditLog.ReadAllAsync());
            }

            using var reopenedFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var reopenedClient = reopenedFactory.CreateClient();
            using var read = await reopenedClient.GetAsync($"{Root}/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var reopenedScope = reopenedFactory.Services.CreateScope();
            var reopenedAuditLog = reopenedScope.ServiceProvider.GetRequiredService<IAuditLog>();
            Assert.Single(await reopenedAuditLog.ReadAllAsync());
        }
        finally
        {
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static async Task<Guid> CreateItemAsync(
        HttpClient client,
        string title = "Item",
        string kind = "general",
        string callerKind = "agent",
        string callerLabel = "api test")
    {
        using var request = Mutation(HttpMethod.Post, Root,
            $$"""{"title":"{{title}}","description":"Description for {{title}}","kind":"{{kind}}"}""",
            includeVersion: false,
            callerKind: callerKind,
            callerLabel: callerLabel);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static HttpRequestMessage Mutation(
        HttpMethod method,
        string path,
        string body,
        string? ifMatch = null,
        string? origin = "http://localhost",
        bool includeVersion = true,
        string clientLabel = "agent",
        bool includeClientLabel = false,
        bool includeAttribution = true,
        string callerKind = "agent",
        string? callerLabel = "api test")
    {
        if (includeAttribution && IsCallerAttributedWrite(path))
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject json && !json.ContainsKey("attribution"))
                {
                    if (method == HttpMethod.Post && path == Root && callerKind == "agent")
                        json["difficulty"] ??= "low";
                    json["attribution"] = new JsonObject
                    {
                        ["kind"] = callerKind,
                        ["label"] = callerLabel
                    };
                    body = json.ToJsonString();
                }
            }
            catch (JsonException)
            {
            }
        }

        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (includeClientLabel)
            request.Headers.TryAddWithoutValidation("X-Cylon-Client", clientLabel);
        if (origin is not null)
            request.Headers.TryAddWithoutValidation("Origin", origin);
        if (includeVersion && ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static bool IsCallerAttributedWrite(string path) =>
        path == Root
        || path.EndsWith("/ready", StringComparison.Ordinal)
        || path.EndsWith("/unblock", StringComparison.Ordinal)
        || path.EndsWith("/cancel", StringComparison.Ordinal)
        || path.EndsWith("/dependencies", StringComparison.Ordinal)
        || path.EndsWith("/verification-criteria", StringComparison.Ordinal)
        || path.EndsWith("/decomposition", StringComparison.Ordinal);

    private static JsonElement ResolveSchema(JsonElement schema, JsonElement schemas)
    {
        if (schema.TryGetProperty("oneOf", out var options))
        {
            var referenceOption = options.EnumerateArray()
                .FirstOrDefault(option => option.TryGetProperty("$ref", out _));
            if (referenceOption.ValueKind != JsonValueKind.Undefined)
                return ResolveSchema(referenceOption, schemas);
        }

        if (!schema.TryGetProperty("$ref", out var reference))
            return schema;
        var name = reference.GetString()!.Split('/')[^1];
        return schemas.GetProperty(name);
    }

    private static async Task<Guid> ReadResponseIdAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.StartsWith("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }
}
