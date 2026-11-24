using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Application.Auditing;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class WorkItemLifecycleApiTests
{
    private const string Root = "/api/work-items";

    [Theory]
    [InlineData("00000000-0000-0000-0000-0000000000ac", true)]
    [InlineData("00000000-0000-0000-0000-000000000011", false)]
    public async Task Retrospective_StartUsesCanonicalEligibility(string id, bool selected)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await SeedRetrospectiveSampleItemAsync(factory.Services, Guid.Parse(id), DateTimeOffset.UtcNow);
        await ApproveRetrospectiveTestItemAsync(client, itemId);
        using var response = await client.SendAsync(Mutation(HttpMethod.Post, $"{Root}/{itemId}/retrospective/start",
            """{"selectionReasons":["attemptCount"]}"""));
        Assert.Equal(selected ? HttpStatusCode.OK : HttpStatusCode.Conflict, response.StatusCode);
        if (selected)
        {
            using var record = await response.Content.ReadFromJsonAsync<JsonDocument>();
            Assert.Equal("sample", record!.RootElement.GetProperty("selectionReasons")[0].GetString());
        }
    }

    [Fact]
    public async Task Retrospective_StartsOnceForDoneItemWithoutChangingItsStatus()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await SeedRetrospectiveSampleItemAsync(factory.Services, Guid.Parse("00000000-0000-0000-0000-0000000000ac"), DateTimeOffset.UtcNow);
        var path = $"{Root}/{itemId}/retrospective";
        using var missing = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        const string startBody = """{"selectionReasons":["sample"]}""";
        using var premature = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/start", startBody));
        Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);
        await ApproveRetrospectiveTestItemAsync(client, itemId);

        using var started = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/start", startBody));
        started.EnsureSuccessStatusCode();
        using var duplicate = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/start", startBody));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var report = await client.GetFromJsonAsync<JsonDocument>(path);
        Assert.Equal("active", report!.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("endedAt").ValueKind);
        Assert.Equal("sample", report.RootElement.GetProperty("selectionReasons")[0].GetString());
        await AssertStatusAsync(client, itemId, "done");
    }

    [Theory]
    [InlineData(14)]
    [InlineData(15)]
    public async Task Retrospective_UpgradesExistingTaskDatabase(int previousVersion)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"cylon-retrospective-{Guid.NewGuid():N}.sqlite");
        try
        {
            if (previousVersion == 14)
                Cylon.Infrastructure.Persistence.SqliteDatabaseInitializer.Initialize(databasePath);
            Guid itemId;
            using (var initial = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
            using (var client = initial.CreateClient())
            {
                itemId = await SeedRetrospectiveSampleItemAsync(initial.Services, Guid.Parse("00000000-0000-0000-0000-0000000000ac"), DateTimeOffset.UtcNow);
                await ApproveRetrospectiveTestItemAsync(client, itemId);
            }
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = previousVersion == 14
                    ? "DROP TABLE work_item_retrospectives; PRAGMA user_version = 14;"
                    : "DROP TABLE work_item_retrospectives; PRAGMA user_version = 15;";
                command.ExecuteNonQuery();
            }

            using var upgraded = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var upgradedClient = upgraded.CreateClient();
            var path = $"{Root}/{itemId}/retrospective";
            using var start = await upgradedClient.SendAsync(Mutation(HttpMethod.Post, $"{path}/start",
                """{"selectionReasons":["sample"]}"""));
            start.EnsureSuccessStatusCode();
            using var read = await upgradedClient.GetFromJsonAsync<JsonDocument>(path);
            Assert.Equal("active", read!.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retrospective_EndsOnceAndStoresOnlyACompletedReport(bool completes)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await SeedRetrospectiveSampleItemAsync(factory.Services, Guid.Parse("00000000-0000-0000-0000-0000000000ac"), DateTimeOffset.UtcNow);
        var executionId = await ApproveRetrospectiveTestItemAsync(client, itemId);
        var path = $"{Root}/{itemId}/retrospective";
        using var started = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/start",
            """{"selectionReasons":["attemptCount","executionDuration"]}"""));
        started.EnsureSuccessStatusCode();

        using var incomplete = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/complete",
            """{"criteria":[],"missingEvidence":[]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        var criteria = new[]
        {
            "taskDefinition", "planning", "executionApproach", "executionEfficiency", "contextAcquisition",
            "knowledgeUtilisation", "toolUtilisation", "skillEffectiveness", "failureAndRecovery",
            "reviewEffectiveness", "outcome"
        }.Select(name => new
        {
            criterion = name,
            rating = "insufficientEvidence",
            explanation = "The recorded summary does not describe this criterion.",
            evidenceReferences = new[] { $"execution:{executionId}" }
        }).ToArray();
        string ReportBody(Guid id) => JsonSerializer.Serialize(new
        {
            criteria,
            missingEvidence = new[] { new { executionId = id, description = "Dialogue unavailable." } },
            rawToolCalls = "Do not store this content."
        });

        using var wrongExecution = await client.SendAsync(Mutation(HttpMethod.Post, $"{path}/complete",
            ReportBody(Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.BadRequest, wrongExecution.StatusCode);
        using var ended = await client.SendAsync(Mutation(HttpMethod.Post,
            $"{path}/{(completes ? "complete" : "fail")}", completes ? ReportBody(executionId) : "{}"));
        ended.EnsureSuccessStatusCode();

        using var overwrite = await client.SendAsync(Mutation(HttpMethod.Post,
            $"{path}/{(completes ? "fail" : "complete")}", completes ? "{}" : ReportBody(executionId)));
        Assert.Equal(HttpStatusCode.Conflict, overwrite.StatusCode);

        using var saved = await client.GetFromJsonAsync<JsonDocument>(path);
        var record = saved!.RootElement;
        Assert.Equal(completes ? "completed" : "failed", record.GetProperty("status").GetString());
        Assert.True(record.GetProperty("endedAt").GetDateTimeOffset() >= record.GetProperty("startedAt").GetDateTimeOffset());
        var report = record.GetProperty("report");
        if (completes)
        {
            Assert.Equal(11, report.GetProperty("criteria").GetArrayLength());
            Assert.Equal(executionId, report.GetProperty("missingEvidence")[0].GetProperty("executionId").GetGuid());
            Assert.False(report.TryGetProperty("rawToolCalls", out _));
        }
        else
            Assert.Equal(JsonValueKind.Null, report.ValueKind);

        await AssertStatusAsync(client, itemId, "done");
    }

    private static async Task<Guid> ApproveRetrospectiveTestItemAsync(HttpClient client, Guid itemId)
    {
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executionId = await StartAsync(client, itemId, "\"2\"");
        await CompleteAsync(client, itemId, executionId, "\"3\"");
        using var approval = await client.SendAsync(Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/review/success",
            """{"criterionResults":[],"attribution":{"kind":"human"}}""", "\"4\""));
        approval.EnsureSuccessStatusCode();
        return executionId;
    }

    [Fact]
    public async Task RetrospectiveEligibility_DoesNotSelectUnfinishedWork()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);

        var reasons = await ReadRetrospectiveReasonsAsync(client, itemId);

        Assert.Empty(reasons);
    }

    [Theory]
    [InlineData(3, 1, 1, null, "attemptCount")]
    [InlineData(1, 31, 0, null, "executionDuration")]
    [InlineData(2, 31, 1, null, "executionDuration")]
    [InlineData(3, 31, 1, null, "attemptCount", "executionDuration")]
    // These fixed IDs fall in buckets 29 and 30, on either side of the sample cutoff.
    [InlineData(2, 30, 30, "00000000-0000-0000-0000-0000000000ac", "sample")]
    [InlineData(2, 30, 30, "00000000-0000-0000-0000-000000000011")]
    public async Task RetrospectiveEligibility_EvaluatesCompletedAttempts(
        int attemptCount, int firstAttemptMinutes, int laterAttemptMinutes, string? fixedId, params string[] expectedReasons)
    {
        using var factory = new ApiFactory();
        var clock = new RetrospectiveTestClock();
        using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock)));
        using var client = host.CreateClient();
        var itemId = fixedId is null
            ? await CreateItemAsync(client)
            : await SeedRetrospectiveSampleItemAsync(host.Services, Guid.Parse(fixedId), clock.GetUtcNow());
        await MarkReadyAsync(client, itemId, "\"1\"");

        for (var attempt = 0; attempt < attemptCount; attempt++)
        {
            var version = 2 + attempt * 3;
            var executionId = await StartAsync(client, itemId, $"\"{version}\"");
            clock.Advance(TimeSpan.FromMinutes(attempt == 0 ? firstAttemptMinutes : laterAttemptMinutes));
            var finalAttempt = attempt == attemptCount - 1;
            await CompleteWithAttributionAsync(client, itemId, executionId, $"\"{version + 1}\"",
                finalAttempt ? "succeeded" : "failed", "human", "retrospective test");
            using var review = AttributedMutation(HttpMethod.Post,
                $"{Root}/{itemId}/executions/{executionId}/review/{(finalAttempt ? "success" : "failure")}",
                finalAttempt
                    ? """{"criterionResults":[]}"""
                    : """{"recoveryDecision":"retry","cause":"Failure","recommendation":"Retry"}""",
                $"\"{version + 2}\"", "human", "retrospective test");
            using var response = await client.SendAsync(review);
            response.EnsureSuccessStatusCode();
            clock.Advance(TimeSpan.FromHours(1));
        }

        var reasons = await ReadRetrospectiveReasonsAsync(client, itemId);

        Assert.Equal(expectedReasons, reasons);
        Assert.Equal(reasons, await ReadRetrospectiveReasonsAsync(client, itemId));
    }

    private static async Task<Guid> SeedRetrospectiveSampleItemAsync(
        IServiceProvider services, Guid itemId, DateTimeOffset createdAt)
    {
        using var scope = services.CreateScope();
        var items = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var created = WorkItem.New(new WorkItemId(itemId), null, "Sample item", "Stable sampling fixture",
            1, WorkItemStatus.Backlog, WorkItemKind.General, [], [], createdAt, null, null, 0);
        Assert.True(created.IsSuccessGetValue(out var item));

        var stored = await unitOfWork.ExecuteAsync(_ => Task.FromResult(items.Add(item)));
        Assert.True(stored.IsSuccess);
        return itemId;
    }

    private sealed class RetrospectiveTestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }

    private static async Task<string[]> ReadRetrospectiveReasonsAsync(HttpClient client, Guid itemId)
    {
        using var response = await client.GetAsync($"{Root}/{itemId}/retrospective-eligibility");
        response.EnsureSuccessStatusCode();
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var reasons = body.RootElement.GetProperty("reasons").Deserialize<string[]>()!;
        Assert.Equal(reasons.Length > 0, body.RootElement.GetProperty("selected").GetBoolean());
        return reasons;
    }

    [Fact]
    public async Task BlockRouting_ReadyItemRecordsDecisionWithoutStartingAnAttempt()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");

        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/block-routing",
            """{"requestedModel":"model-alias","harness":"codex","routingVersion":1,"reason":"Pre-work confirmation unavailable"}""", "\"2\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var item = await client.GetAsync($"{Root}/{itemId}");
        Assert.Equal("\"3\"", item.Headers.ETag?.Tag);
        using var json = await JsonDocument.ParseAsync(await item.Content.ReadAsStreamAsync());
        Assert.Equal("blocked", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, json.RootElement.GetProperty("attemptCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("currentExecutionId").ValueKind);

        var decision = Assert.Single(await ReadAuditAsync(factory),
            entry => entry.AggregateId == itemId && entry.EventType.EndsWith(".WorkItemRoutingBlocked"));
        Assert.Equal(3, decision.AggregateVersion);
        using var payload = JsonDocument.Parse(decision.SerializedPayload);
        Assert.Equal("model-alias", payload.RootElement.GetProperty("RequestedModel").GetString());
        Assert.Equal("codex", payload.RootElement.GetProperty("Harness").GetString());
        Assert.Equal("Pre-work confirmation unavailable", payload.RootElement.GetProperty("Reason").GetString());

        using var unblock = Mutation(HttpMethod.Post, $"{Root}/{itemId}/unblock", "{}", "\"3\"");
        using var unblockResponse = await client.SendAsync(unblock);
        Assert.Equal(HttpStatusCode.OK, unblockResponse.StatusCode);
        await AssertStatusAsync(client, itemId, "ready");
    }

    [Fact]
    public async Task BlockRouting_RejectsChangedRoutingSettings()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var configure = Mutation(HttpMethod.Put, "/api/settings/model-routing",
            """{"high":"model-alias","strictModelEnforcement":true,"attribution":{"kind":"human"}}""", "\"1\"");
        using var configured = await client.SendAsync(configure);
        configured.EnsureSuccessStatusCode();
        var itemId = await CreateItemAsync(client, difficulty: "high");
        await MarkReadyAsync(client, itemId, "\"1\"");

        using var handoff = await client.GetAsync($"{Root}/{itemId}/handoff");
        handoff.EnsureSuccessStatusCode();
        using var route = await JsonDocument.ParseAsync(await handoff.Content.ReadAsStreamAsync());
        Assert.Equal("model-alias", route.RootElement.GetProperty("model").GetString());
        Assert.Equal(2, route.RootElement.GetProperty("routingVersion").GetInt32());
        Assert.Equal("\"2\"", handoff.Headers.ETag?.Tag);

        using var clear = Mutation(HttpMethod.Put, "/api/settings/model-routing",
            """{"strictModelEnforcement":false,"attribution":{"kind":"human"}}""", "\"2\"");
        using var cleared = await client.SendAsync(clear);
        cleared.EnsureSuccessStatusCode();
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/block-routing",
            """{"requestedModel":"model-alias","harness":"codex","reason":"Unsupported model","routingVersion":2}""",
            handoff.Headers.ETag?.Tag);
        using var response = await client.SendAsync(request);
        await AssertProblemAsync(response, HttpStatusCode.PreconditionFailed, "stale_routing_version");
        await AssertStatusAsync(client, itemId, "ready");
    }

    [Theory]
    [InlineData("backlog", "\"1\"", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("ready", null, HttpStatusCode.PreconditionRequired, "precondition_required")]
    [InlineData("ready", "\"1\"", HttpStatusCode.PreconditionFailed, "stale_version")]
    [InlineData("inProgress", "\"3\"", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("awaitingReview", "\"4\"", HttpStatusCode.BadRequest, "invalid_request")]
    public async Task BlockRouting_RejectsIneligibleStateOrVersion(
        string status, string? version, HttpStatusCode expectedStatus, string errorCode)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        if (status != "backlog")
            await MarkReadyAsync(client, itemId, "\"1\"");
        if (status is "inProgress" or "awaitingReview")
        {
            var executionId = await StartAsync(client, itemId, "\"2\"");
            if (status == "awaitingReview")
            {
                using var complete = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions/{executionId}/complete",
                    """{"outcome":"succeeded","summary":"The attempt finished"}""", "\"3\"");
                using var completed = await client.SendAsync(complete);
                completed.EnsureSuccessStatusCode();
            }
        }

        using var before = await client.GetAsync($"{Root}/{itemId}");
        var auditBefore = await ReadAuditAsync(factory);
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/block-routing",
            """{"requestedModel":"model-alias","harness":"codex","routingVersion":1,"reason":"Unsupported model"}""", version);
        using var response = await client.SendAsync(request);
        await AssertProblemAsync(response, expectedStatus, errorCode);

        using var after = await client.GetAsync($"{Root}/{itemId}");
        Assert.Equal(before.Headers.ETag, after.Headers.ETag);
        await AssertStatusAsync(client, itemId, status);
        Assert.Equal(auditBefore.Count, (await ReadAuditAsync(factory)).Count);
    }

    [Fact]
    public async Task BlockRouting_RejectedItemKeepsPreviousAttempt()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        var criterionId = Guid.NewGuid();
        using var criteria = Mutation(HttpMethod.Put, $"{Root}/{itemId}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"The change works","verificationMethod":"manual"}]}""",
            "\"1\"");
        using var criteriaResponse = await client.SendAsync(criteria);
        criteriaResponse.EnsureSuccessStatusCode();
        await MarkReadyAsync(client, itemId, "\"2\"");
        var executionId = await StartAsync(client, itemId, "\"3\"");

        using var complete = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"Ready for review"}""", "\"4\"");
        using var completed = await client.SendAsync(complete);
        completed.EnsureSuccessStatusCode();
        using var review = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions/{executionId}/review/success",
            $$$"""{"criterionResults":[{"criterionId":"{{{criterionId}}}","passed":false}],"attribution":{"kind":"human"}}""",
            "\"5\"");
        using var reviewed = await client.SendAsync(review);
        reviewed.EnsureSuccessStatusCode();
        await AssertStatusAsync(client, itemId, "rejected");

        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/block-routing",
            """{"requestedModel":"model-alias","harness":"codex","routingVersion":1,"reason":"Unsupported model"}""", "\"6\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var item = await client.GetAsync($"{Root}/{itemId}");
        Assert.Equal("\"7\"", item.Headers.ETag?.Tag);
        using var json = await JsonDocument.ParseAsync(await item.Content.ReadAsStreamAsync());
        Assert.Equal("blocked", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());

        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var attempt = Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(executionId, attempt.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task HandoffRequiresAnEligibleItemWithCompletedDependencies()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var dependencyId = await CreateItemAsync(client, "Dependency");
        var itemId = await CreateItemAsync(client, "Dependent");
        var path = $"{Root}/{itemId}/handoff";

        using var backlog = await client.GetAsync(path);
        await AssertProblemAsync(backlog, HttpStatusCode.Conflict, "handoff_ineligible");

        using var dependencies = Mutation(HttpMethod.Put, $"{Root}/{itemId}/dependencies",
            $$"""{"dependencies":["{{dependencyId}}"]}""", "\"1\"");
        using var saved = await client.SendAsync(dependencies);
        saved.EnsureSuccessStatusCode();
        await MarkReadyAsync(client, itemId, "\"2\"");

        using var unfinished = await client.GetAsync(path);
        await AssertProblemAsync(unfinished, HttpStatusCode.Conflict, "handoff_ineligible");

        await MarkReadyAsync(client, dependencyId, "\"1\"");
        var dependencyExecution = await StartAsync(client, dependencyId, "\"2\"");
        await CompleteAsync(client, dependencyId, dependencyExecution, "\"3\"");
        using var review = AttributedMutation(HttpMethod.Post,
            $"{Root}/{dependencyId}/executions/{dependencyExecution}/review/success",
            """{"criterionResults":[]}""", "\"4\"", "agent", "handoff test");
        using var reviewed = await client.SendAsync(review);
        reviewed.EnsureSuccessStatusCode();

        using var ready = await client.GetAsync(path);
        ready.EnsureSuccessStatusCode();

        var execution = await StartAsync(client, itemId, "\"3\"");
        using var running = await client.GetAsync(path);
        await AssertProblemAsync(running, HttpStatusCode.Conflict, "handoff_ineligible");

        await CompleteAsync(client, itemId, execution, "\"4\"");
        using var awaitingReview = await client.GetAsync(path);
        await AssertProblemAsync(awaitingReview, HttpStatusCode.Conflict, "handoff_ineligible");
    }

    [Fact]
    public async Task ChildHandoffUsesItsOwnSavedDifficultyAndCurrentSettings()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client, "Parent", difficulty: "low");
        using var decompose = Mutation(HttpMethod.Post, $"{Root}/{parentId}/decomposition",
            $$$"""
            {"children":[{"referenceId":"{{{Guid.NewGuid()}}}","parentId":"{{{parentId}}}",
            "title":"Child","description":"Child scope","kind":"general","difficulty":"high",
            "dependencies":[],"verificationCriteria":[]}],"attribution":{"kind":"agent"}}
            """, "\"1\"");
        using var decomposed = await client.SendAsync(decompose);
        decomposed.EnsureSuccessStatusCode();
        var children = await decomposed.Content.ReadFromJsonAsync<JsonElement>();
        var itemId = Assert.Single(children.GetProperty("ids").EnumerateArray()).GetGuid();
        await MarkReadyAsync(client, itemId, "\"1\"");
        const string settingsPath = "/api/settings/model-routing";
        using var initial = await client.GetAsync(settingsPath);
        using var configure = Mutation(HttpMethod.Put, settingsPath,
            """{"low":"fast","high":"deep","strictModelEnforcement":true,"attribution":{"kind":"human"}}""",
            initial.Headers.ETag!.Tag);
        using var configured = await client.SendAsync(configure);
        configured.EnsureSuccessStatusCode();

        var path = $"{Root}/{itemId}/handoff";
        var routed = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("deep", routed.GetProperty("model").GetString());
        Assert.True(routed.GetProperty("strictModelEnforcement").GetBoolean());

        using var clear = Mutation(HttpMethod.Put, settingsPath,
            """{"low":"fast","strictModelEnforcement":true,"attribution":{"kind":"human"}}""",
            configured.Headers.ETag!.Tag);
        using var cleared = await client.SendAsync(clear);
        cleared.EnsureSuccessStatusCode();

        var fallback = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(JsonValueKind.Null, fallback.GetProperty("model").ValueKind);
        Assert.False(fallback.GetProperty("strictModelEnforcement").GetBoolean());
        var item = await client.GetFromJsonAsync<JsonElement>($"{Root}/{itemId}");
        Assert.Equal("ready", item.GetProperty("status").GetString());
        Assert.Equal(0, item.GetProperty("attemptCount").GetInt32());
    }

    [Fact]
    public async Task HandoffRequiresTheDifficultyToBeSaved()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: null);
        await MarkReadyAsync(client, itemId, "\"1\"");

        var path = $"{Root}/{itemId}/handoff";
        using var unrated = await client.GetAsync(path);
        await AssertProblemAsync(unrated, HttpStatusCode.Conflict, "difficulty_required");

        using var rate = Mutation(HttpMethod.Put, $"{Root}/{itemId}/difficulty",
            """{"difficulty":"veryHigh"}""", "\"2\"");
        using var rated = await client.SendAsync(rate);
        rated.EnsureSuccessStatusCode();

        using var handoff = await client.GetAsync(path);
        handoff.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task RateDifficulty_PersistsTheRatingAndRejectsASecondRating()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: null);
        var path = $"{Root}/{itemId}/difficulty";
        using var first = Mutation(HttpMethod.Put, path, """{"difficulty":"high"}""", "\"1\"");

        using var firstResponse = await client.SendAsync(first);

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        using var read = await client.GetAsync($"{Root}/{itemId}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal("high", item.RootElement.GetProperty("difficulty").GetString());
        Assert.Equal(2, item.RootElement.GetProperty("version").GetInt32());

        using var second = Mutation(HttpMethod.Put, path, """{"difficulty":"low"}""", "\"2\"");
        using var secondResponse = await client.SendAsync(second);
        await AssertProblemAsync(secondResponse, HttpStatusCode.Conflict, "business_rule_violation");
    }

    [Fact]
    public async Task RateDifficulty_ConcurrentWritesPreserveTheFirstCommittedRating()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: null);
        var path = $"{Root}/{itemId}/difficulty";
        using var first = Mutation(HttpMethod.Put, path, """{"difficulty":"high"}""", "\"1\"");
        using var second = Mutation(HttpMethod.Put, path, """{"difficulty":"low"}""", "\"1\"");

        var responses = await Task.WhenAll(client.SendAsync(first), client.SendAsync(second));
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];
        var firstWon = firstResponse.StatusCode == HttpStatusCode.OK;

        Assert.Equal(HttpStatusCode.OK, (firstWon ? firstResponse : secondResponse).StatusCode);
        await AssertProblemAsync(firstWon ? secondResponse : firstResponse,
            HttpStatusCode.PreconditionFailed, "stale_version");
        using var read = await client.GetAsync($"{Root}/{itemId}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(firstWon ? "high" : "low", item.RootElement.GetProperty("difficulty").GetString());
        Assert.Equal(2, item.RootElement.GetProperty("version").GetInt32());
        var audit = await ReadAuditAsync(factory);
        Assert.Single(audit, entry => entry.EventType == typeof(WorkItemDifficultySet).FullName);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("cancelled")]
    public async Task RateDifficulty_TerminalItemsRemainUnrated(string status)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: null);
        var path = $"{Root}/{itemId}";
        if (status == "done")
        {
            await MarkReadyAsync(client, itemId, "\"1\"");
            var execution = await StartAsync(client, itemId, "\"2\"");
            await CompleteAsync(client, itemId, execution, "\"3\"");
            using var review = Mutation(HttpMethod.Post, $"{path}/executions/{execution}/review/success",
                """{"criterionResults":[],"attribution":{"kind":"human"}}""", "\"4\"");
            using var reviewed = await client.SendAsync(review);
            Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        }
        else
        {
            using var cancel = Mutation(HttpMethod.Post, $"{path}/cancel", """{"reason":"Stopped"}""", "\"1\"");
            using var cancelled = await client.SendAsync(cancel);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        }

        using var before = await client.GetAsync(path);
        var version = before.Headers.ETag!.Tag;
        using var rating = Mutation(HttpMethod.Put, $"{path}/difficulty", """{"difficulty":"medium"}""", version);

        using var response = await client.SendAsync(rating);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        using var read = await client.GetAsync(path);
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(status, item.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, item.RootElement.GetProperty("difficulty").ValueKind);
        Assert.Equal(version, read.Headers.ETag!.Tag);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"difficulty":null}""")]
    [InlineData("""{"difficulty":10}""")]
    [InlineData("""{"difficulty":"extreme"}""")]
    public async Task RateDifficulty_RejectsInvalidRatingsWithoutChangingVersion(string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: null);
        var path = $"{Root}/{itemId}";
        using var request = Mutation(HttpMethod.Put, $"{path}/difficulty", body, "\"1\"");

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        using var read = await client.GetAsync(path);
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(JsonValueKind.Null, item.RootElement.GetProperty("difficulty").ValueKind);
        Assert.Equal("\"1\"", read.Headers.ETag!.Tag);
    }

    [Theory]
    [InlineData("ready", "{}")]
    [InlineData("executions", "{}")]
    [InlineData("executions/{execution}/complete", """{"outcome":"failed","summary":"Failed"}""")]
    [InlineData("executions/{execution}/review/success", """{"criterionResults":[],"attribution":{"kind":"human"}}""")]
    [InlineData("executions/{execution}/review/failure", """{"recoveryDecision":"retry","cause":"Cause","recommendation":"Fix","attribution":{"kind":"human"}}""")]
    [InlineData("executions/{execution}/review/decompose", """{"children":[{"id":"11111111-1111-4111-8111-111111111111","parentId":"22222222-2222-4222-8222-222222222222","title":"Child","description":"","kind":"general","dependencies":[],"verificationCriteria":[]}],"attribution":{"kind":"human"}}""")]
    [InlineData("unblock", "{}")]
    [InlineData("cancel", """{"reason":"Stopped"}""")]
    public async Task LifecycleMutations_RequireCurrentVersionAndLeaveNoPartialState(string action, string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var path = $"{Root}/{itemId}/{action.Replace("{execution}", Guid.NewGuid().ToString())}";
        using var auditScope = factory.Services.CreateScope();
        var before = (await auditScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync()).Count;

        using var missing = Mutation(HttpMethod.Post, path, body);
        using var missingResponse = await client.SendAsync(missing);
        await AssertProblemAsync(missingResponse, HttpStatusCode.PreconditionRequired, "precondition_required");
        using var stale = Mutation(HttpMethod.Post, path, body, "\"1\"");
        using var staleResponse = await client.SendAsync(stale);
        await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        await AssertStatusAsync(client, itemId, "ready");
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(before, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync()).Count);
        foreach (var history in new[] { "executions", "reviews" })
        {
            using var response = await client.GetAsync($"{Root}/{itemId}/{history}");
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Empty(json.RootElement.GetProperty("items").EnumerateArray());
        }
    }

    [Fact]
    public async Task DirectBlock_IsNotAvailableOrAdvertised()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/block",
            """{"reason":"An execution must discover the blocker"}""", "\"1\"");

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.MethodNotAllowed, "method_not_allowed");
        await AssertStatusAsync(client, itemId, "backlog");
        using var openApi = await client.GetAsync("/openapi/v1.json");
        using var json = await JsonDocument.ParseAsync(await openApi.Content.ReadAsStreamAsync());
        Assert.False(json.RootElement.GetProperty("paths").TryGetProperty($"{Root}/{{id}}/block", out _));
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, ",\"difficulty\":\"unknown\"")]
    [InlineData(true, "")]
    [InlineData(true, ",\"difficulty\":\"unknown\"")]
    public async Task Decomposition_RejectsAnAgentBatchWithAnInvalidChildRating(
        bool recovery, string invalidDifficulty)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client, difficulty: "veryHigh");
        var path = $"{Root}/{parentId}/decomposition";
        if (recovery)
        {
            await MarkReadyAsync(client, parentId, "\"1\"");
            var executionId = await StartAsync(client, parentId, "\"2\"");
            await CompleteWithAttributionAsync(client, parentId, executionId, "\"3\"", "failed", "human", "executor");
            path = $"{Root}/{parentId}/executions/{executionId}/review/decompose";
        }

        using var beforeResponse = await client.GetAsync($"{Root}/{parentId}");
        var before = await beforeResponse.Content.ReadAsStringAsync();
        var referenceProperty = recovery ? "id" : "referenceId";
        using var request = Mutation(HttpMethod.Post, path, $$$"""
            {"cause":"Defect","recommendation":"Split","recoveryReason":"Clear","resolutionIsClear":true,
            "children":[{"{{{referenceProperty}}}":"{{{Guid.NewGuid()}}}","parentId":"{{{parentId}}}",
            "title":"Valid","description":"First child","kind":"general","dependencies":[],
            "verificationCriteria":[],"difficulty":"low"},
            {"{{{referenceProperty}}}":"{{{Guid.NewGuid()}}}","parentId":"{{{parentId}}}",
            "title":"Invalid","description":"Second child","kind":"general","dependencies":[],
            "verificationCriteria":[]{{{invalidDifficulty}}}}],
            "attribution":{"kind":"agent"}}
            """, beforeResponse.Headers.ETag!.Tag);

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
        using var parentResponse = await client.GetAsync($"{Root}/{parentId}");
        Assert.Equal(before, await parentResponse.Content.ReadAsStringAsync());
        using var childrenResponse = await client.GetAsync($"{Root}?parentId={parentId}");
        using var children = await JsonDocument.ParseAsync(await childrenResponse.Content.ReadAsStreamAsync());
        Assert.Empty(children.RootElement.GetProperty("items").EnumerateArray());
        using var reviewsResponse = await client.GetAsync($"{Root}/{parentId}/reviews");
        using var reviews = await JsonDocument.ParseAsync(await reviewsResponse.Content.ReadAsStreamAsync());
        Assert.Empty(reviews.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task RecoveryDecomposition_PersistsChildrenAndGatesRetryUntilTheyAreDone()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client, difficulty: "veryHigh");
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executionId = await StartAsync(client, itemId, "\"2\"");
        using var complete = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"failed","summary":"Correction required"}""", "\"3\"");
        using var completed = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);

        using var recovery = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions/{executionId}/review/decompose",
            $$$"""
            {"cause":"Defect","recommendation":"Split the correction","recoveryReason":"A clear correction",
            "resolutionIsClear":true,"children":[{"id":"{{{Guid.NewGuid()}}}","parentId":"{{{itemId}}}",
            "title":"Correction","description":"Fix the cause","kind":"implementation","difficulty":"medium","dependencies":[],"verificationCriteria":[]}],
            "attribution":{"kind":"agent","label":"recovery reviewer"}}
            """, "\"4\"");
        using var recovered = await client.SendAsync(recovery);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        using var reviews = await client.GetAsync($"{Root}/{itemId}/reviews");
        using var reviewsJson = await JsonDocument.ParseAsync(await reviews.Content.ReadAsStreamAsync());
        var review = Assert.Single(reviewsJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("decompose", review.GetProperty("recoveryDecision").GetString());
        var childId = Assert.Single(review.GetProperty("recoveryChildIds").EnumerateArray()).GetGuid();
        using var parent = await client.GetAsync($"{Root}/{itemId}");
        using var parentJson = await JsonDocument.ParseAsync(await parent.Content.ReadAsStreamAsync());
        Assert.Equal(childId, Assert.Single(parentJson.RootElement.GetProperty("dependencies").EnumerateArray()).GetGuid());
        Assert.Equal("veryHigh", parentJson.RootElement.GetProperty("difficulty").GetString());
        using var child = await client.GetAsync($"{Root}/{childId}");
        using var childJson = await JsonDocument.ParseAsync(await child.Content.ReadAsStreamAsync());
        Assert.Equal("medium", childJson.RootElement.GetProperty("difficulty").GetString());
        Assert.Equal("backlog", childJson.RootElement.GetProperty("status").GetString());

        using var premature = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"5\"");
        using var prematureResponse = await client.SendAsync(premature);
        await AssertProblemAsync(prematureResponse, HttpStatusCode.BadRequest, "invalid_request");
        await MarkReadyAsync(client, childId, "\"1\"");
        var childExecution = await StartAsync(client, childId, "\"2\"");
        await CompleteAsync(client, childId, childExecution, "\"3\"");
        using var childReview = Mutation(HttpMethod.Post,
            $"{Root}/{childId}/executions/{childExecution}/review/success",
            """{"criterionResults":[],"attribution":{"kind":"human","label":"child reviewer"}}""", "\"4\"");
        using var childReviewResponse = await client.SendAsync(childReview);
        Assert.Equal(HttpStatusCode.OK, childReviewResponse.StatusCode);
        await StartAsync(client, itemId, "\"5\"");
    }

    [Fact]
    public async Task Execution_StartAndCompletion_UseSeparateCallerClaimsWithoutActorSetup()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        using var start = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions",
            """{"provider":"test-provider","model":"test-model","attribution":{"kind":"agent","label":"worker"}}""",
            "\"2\"");
        start.Headers.Remove("X-Cylon-Client");
        using var started = await client.SendAsync(start);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var executionId = await ReadIdAsync(started);

        using var complete = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"The attempt passed.","attribution":{"kind":"human","label":"operator"}}""",
            "\"3\"");
        complete.Headers.Remove("X-Cylon-Client");
        using var completed = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await AssertStatusAsync(client, itemId, "awaitingReview");

        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("executorId").ValueKind);
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("executorKind").ValueKind);
        Assert.Equal("test-provider", execution.GetProperty("provider").GetString());
        Assert.Equal("test-model", execution.GetProperty("model").GetString());
        Assert.Equal("agent", execution.GetProperty("startAttribution").GetProperty("kind").GetString());
        Assert.Equal("worker", execution.GetProperty("startAttribution").GetProperty("label").GetString());
        Assert.Equal("caller", execution.GetProperty("startAttribution").GetProperty("source").GetString());
        Assert.Equal("human", execution.GetProperty("completionAttribution").GetProperty("kind").GetString());
        Assert.Equal("operator", execution.GetProperty("completionAttribution").GetProperty("label").GetString());
        Assert.Equal("caller", execution.GetProperty("completionAttribution").GetProperty("source").GetString());
    }

    [Fact]
    public async Task RoutedExecution_StartPreservesRequestedModelSeparatelyFromActualModel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var path = $"{Root}/{itemId}/executions";
        using var start = Mutation(HttpMethod.Post, path,
            """{"provider":"test-provider","model":"unknown","requestedModel":"route-alias","attribution":{"kind":"agent"}}""",
            "\"2\"");
        using var started = await client.SendAsync(start);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);

        using var history = await client.GetAsync(path);
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("route-alias", execution.GetProperty("requestedModel").GetString());
        Assert.Equal("unknown", execution.GetProperty("model").GetString());
    }

    [Theory]
    [InlineData("retry", "ready")]
    [InlineData("review", "awaitingReview")]
    public async Task ConfirmedModelMismatch_BlocksCompletionUntilRecovery(string decision, string status)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var itemPath = $"{Root}/{itemId}";
        var historyPath = $"{itemPath}/executions";
        using var start = Mutation(HttpMethod.Post, historyPath,
            """{"provider":"test-provider","model":"unknown","requestedModel":"route-alias","attribution":{"kind":"agent"}}""",
            "\"2\"");
        using var started = await client.SendAsync(start);
        var executionId = await ReadIdAsync(started);
        var attemptPath = $"{historyPath}/{executionId}";
        const string completion = """
            {"outcome":"succeeded","summary":"The attempt passed.","actualModel":"observed-model",
             "modelMismatch":true,"attribution":{"kind":"agent","label":"coordinator"}}
            """;
        await ExpectAsync($"{attemptPath}/complete",
            """{"outcome":"succeeded","summary":"Missing evidence","modelMismatch":true}""",
            "\"3\"", HttpStatusCode.BadRequest);
        await ExpectAsync($"{attemptPath}/complete",
            """{"outcome":"succeeded","summary":"Matching evidence","actualModel":"route-alias","modelMismatch":true}""",
            "\"3\"", HttpStatusCode.BadRequest);
        await ExpectAsync($"{attemptPath}/complete", completion, "\"2\"", HttpStatusCode.PreconditionFailed);
        await ExpectAsync($"{attemptPath}/complete", completion, "\"3\"", HttpStatusCode.OK);
        using var blocked = await client.GetFromJsonAsync<JsonDocument>(itemPath);
        Assert.Equal("blocked", blocked!.RootElement.GetProperty("status").GetString());
        Assert.Equal(executionId, blocked.RootElement.GetProperty("currentExecutionId").GetGuid());
        using var before = await client.GetFromJsonAsync<JsonDocument>(historyPath);
        var attempt = Assert.Single(before!.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("succeeded", attempt.GetProperty("outcome").GetString());
        Assert.Equal("route-alias", attempt.GetProperty("requestedModel").GetString());
        Assert.Equal("observed-model", attempt.GetProperty("model").GetString());

        await ExpectAsync($"{itemPath}/unblock", "{}", "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync(historyPath, "{}", "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync($"{attemptPath}/review/success", """{"criterionResults":[],"attribution":{"kind":"human"}}""", "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync($"{attemptPath}/complete", completion, "\"4\"", HttpStatusCode.BadRequest);
        var recoveryPath = $"{attemptPath}/model-mismatch/recover";
        var recovery = JsonSerializer.Serialize(new { decision, attribution = new { kind = "human", label = "recovery operator" } });
        await ExpectAsync(recoveryPath, recovery, null, HttpStatusCode.PreconditionRequired);
        await ExpectAsync(recoveryPath, """{"decision":"review"}""", "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync(recoveryPath, """{"decision":"review","attribution":{"kind":"agent"}}""",
            "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync(recoveryPath, recovery, "\"3\"", HttpStatusCode.PreconditionFailed);
        await ExpectAsync($"{historyPath}/{Guid.NewGuid()}/model-mismatch/recover", recovery, "\"4\"", HttpStatusCode.BadRequest);
        await ExpectAsync(recoveryPath, recovery, "\"4\"", HttpStatusCode.OK);
        await ExpectAsync(recoveryPath, recovery, "\"5\"", HttpStatusCode.BadRequest);

        using var recovered = await client.GetFromJsonAsync<JsonDocument>(itemPath);
        Assert.Equal(status, recovered!.RootElement.GetProperty("status").GetString());
        var current = recovered.RootElement.GetProperty("currentExecutionId");
        if (decision == "review")
            Assert.Equal(executionId, current.GetGuid());
        else
            Assert.Equal(JsonValueKind.Null, current.ValueKind);
        using var after = await client.GetFromJsonAsync<JsonDocument>(historyPath);
        Assert.Equal(before.RootElement.GetRawText(), after!.RootElement.GetRawText());

        using var auditScope = factory.Services.CreateScope();
        var audit = auditScope.ServiceProvider.GetRequiredService<IAuditLog>();
        var recorded = Assert.Single(await audit.ReadAllAsync(),
            entry => entry.EventType.EndsWith(".WorkItemModelMismatchRecovered", StringComparison.Ordinal));
        Assert.Equal(itemId, recorded.AggregateId);
        using var payload = JsonDocument.Parse(recorded.SerializedPayload);
        Assert.Equal(decision, payload.RootElement.GetProperty("Decision").GetString());
        Assert.Equal("recovery operator", payload.RootElement.GetProperty("Attribution").GetProperty("Label").GetString());

        if (decision == "review")
            await ExpectAsync($"{attemptPath}/review/success",
                """{"criterionResults":[],"attribution":{"kind":"human"}}""", "\"5\"", HttpStatusCode.OK);
        else
            Assert.NotEqual(executionId, await StartAsync(client, itemId, "\"5\""));

        async Task ExpectAsync(string path, string body, string? etag, HttpStatusCode expected)
        {
            using var request = Mutation(HttpMethod.Post, path, body, etag);
            using var response = await client.SendAsync(request);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoutedExecution_PersistsActualModelBeforeOrAtCompletion(bool beforeCompletion)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var path = $"{Root}/{itemId}/executions";
        using var start = Mutation(HttpMethod.Post, path,
            """{"provider":"test-provider","model":"unknown","requestedModel":"route-alias","attribution":{"kind":"agent"}}""",
            "\"2\"");
        using var started = await client.SendAsync(start);
        var executionId = await ReadIdAsync(started);

        if (beforeCompletion)
        {
            using var invalidEvidence = Mutation(HttpMethod.Put, $"{path}/{executionId}/model",
                """{"actualModel":" Unknown ","attribution":{"kind":"agent"}}""", "\"3\"");
            using var invalid = await client.SendAsync(invalidEvidence);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

            using var update = Mutation(HttpMethod.Put, $"{path}/{executionId}/model",
                """{"actualModel":"observed-model","attribution":{"kind":"agent"}}""", "\"3\"");
            using var updated = await client.SendAsync(update);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var repeatedUpdate = Mutation(HttpMethod.Put, $"{path}/{executionId}/model",
                """{"actualModel":"observed-model","attribution":{"kind":"agent"}}""", "\"3\"");
            using var repeated = await client.SendAsync(repeatedUpdate);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

            using var conflictingUpdate = Mutation(HttpMethod.Put, $"{path}/{executionId}/model",
                """{"actualModel":"other-model","attribution":{"kind":"agent"}}""", "\"3\"");
            using var conflict = await client.SendAsync(conflictingUpdate);
            Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);

            using var auditScope = factory.Services.CreateScope();
            var audit = auditScope.ServiceProvider.GetRequiredService<IAuditLog>();
            var evidence = Assert.Single(await audit.ReadAllAsync(),
                entry => entry.EventType.EndsWith(".WorkExecutionModelRecorded", StringComparison.Ordinal));
            Assert.Equal(executionId, evidence.AggregateId);
            using var payload = JsonDocument.Parse(evidence.SerializedPayload);
            Assert.Equal("observed-model", payload.RootElement.GetProperty("Model").GetString());

            using var activeHistory = await client.GetAsync(path);
            using var activeJson = await JsonDocument.ParseAsync(await activeHistory.Content.ReadAsStreamAsync());
            var active = Assert.Single(activeJson.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("observed-model", active.GetProperty("model").GetString());
            Assert.Equal(JsonValueKind.Null, active.GetProperty("completedAt").ValueKind);
        }

        var completion = beforeCompletion
            ? """{"outcome":"succeeded","summary":"The attempt passed."}"""
            : """{"outcome":"succeeded","summary":"The attempt passed.","actualModel":"observed-model"}""";
        using var complete = Mutation(HttpMethod.Post, $"{path}/{executionId}/complete", completion, "\"3\"");
        using var completed = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);

        using var lateUpdate = Mutation(HttpMethod.Put, $"{path}/{executionId}/model",
            """{"actualModel":"late-model","attribution":{"kind":"agent"}}""", "\"4\"");
        using var rejected = await client.SendAsync(lateUpdate);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        using var history = await client.GetAsync(path);
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("route-alias", execution.GetProperty("requestedModel").GetString());
        Assert.Equal("observed-model", execution.GetProperty("model").GetString());
        Assert.Equal("succeeded", execution.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("unknown", "unknown")]
    [InlineData("test-provider", "unknown")]
    [InlineData("unknown", "test-model")]
    public async Task AgentExecutionStart_PersistsUnknownAndMixedMetadata(string provider, string model)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var body = JsonSerializer.Serialize(new
        {
            provider,
            model,
            attribution = new { kind = "agent", label = "worker" }
        });
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", body, "\"2\"");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertStatusAsync(client, itemId, "inProgress");
        var execution = await ReadSingleExecutionAsync(client, itemId);
        Assert.Equal(provider, execution.GetProperty("provider").GetString());
        Assert.Equal(model, execution.GetProperty("model").GetString());
    }

    [Fact]
    public async Task CallerReview_CanReviewPendingLegacyExecutionWithoutActorProvisioning()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var formerExecutorId = Guid.NewGuid();
        var executionId = await StartLegacyExecutionAsync(factory, itemId, formerExecutorId);
        await CompleteLegacyExecutionAsync(factory, itemId, executionId, formerExecutorId);

        using var review = AttributedMutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/review/success",
            """{"criterionResults":[]}""", "\"4\"", "agent", "new reviewer");
        using var response = await client.SendAsync(review);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var recordedReview = await ReadSingleReviewAsync(client, itemId);
        Assert.Equal(formerExecutorId, recordedReview.GetProperty("executorId").GetGuid());
        Assert.Equal(JsonValueKind.Null, recordedReview.GetProperty("reviewerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, recordedReview.GetProperty("isSelfReview").ValueKind);
        Assert.Equal("agent", recordedReview.GetProperty("reviewAttribution").GetProperty("kind").GetString());
        Assert.Equal("new reviewer", recordedReview.GetProperty("reviewAttribution").GetProperty("label").GetString());
        Assert.Equal("caller", recordedReview.GetProperty("reviewAttribution").GetProperty("source").GetString());
        await AssertStatusAsync(client, itemId, "done");
    }

    [Fact]
    public async Task ExecutionStart_RejectsInvalidClaimsAndMetadataWithoutWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        using var auditScope = factory.Services.CreateScope();
        var auditLog = auditScope.ServiceProvider.GetRequiredService<IAuditLog>();
        var auditCount = (await auditLog.ReadAllAsync()).Count;
        var invalidRequests = new (string Body, string Code)[]
        {
            ("""{"provider":"test-provider","model":"test-model"}""", "invalid_attribution"),
            ("""{"provider":"test-provider","model":"test-model","attribution":{"kind":"Agent"}}""", "invalid_attribution"),
            ("""{"provider":"test-provider","model":"test-model","attribution":{"kind":"agent"},"attribution":{"kind":"human"}}""",
                "invalid_attribution"),
            ("""{"actorId":"11111111-1111-4111-8111-111111111111","attribution":{"kind":"agent"},"provider":"test-provider","model":"test-model"}""",
                "legacy_attribution_not_supported"),
            ("""{"model":"test-model","attribution":{"kind":"agent"}}""", "invalid_execution_metadata"),
            ("""{"provider":"test-provider","model":null,"attribution":{"kind":"agent"}}""", "invalid_execution_metadata"),
            ("""{"provider":42,"model":"test-model","attribution":{"kind":"agent"}}""", "invalid_execution_metadata"),
            ("""{"provider":"test-provider","model":[],"attribution":{"kind":"agent"}}""", "invalid_execution_metadata"),
            ("""{"provider":"test-provider","model":"test-model","attribution":{"kind":"human"}}""",
                "invalid_execution_metadata"),
            ("""{"provider":42,"attribution":{"kind":"human"}}""", "invalid_execution_metadata"),
            ("""{"model":false,"attribution":{"kind":"human"}}""", "invalid_execution_metadata")
        };

        foreach (var (body, code) in invalidRequests)
        {
            using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", body,
                "\"2\"", includeAttribution: false);
            request.Headers.Remove("X-Cylon-Client");
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
        }

        await AssertStatusAsync(client, itemId, "ready");
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Empty(historyJson.RootElement.GetProperty("items").EnumerateArray());
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(auditCount, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>()
            .ReadAllAsync()).Count);
    }

    [Theory]
    [InlineData("""{"attribution":{"kind":"human"}}""")]
    [InlineData("""{"provider":null,"model":null,"attribution":{"kind":"human"}}""")]
    public async Task HumanExecutionStart_AcceptsOmittedOrNullMetadata(string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", body, "\"2\"",
            includeAttribution: false);
        request.Headers.Remove("X-Cylon-Client");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("provider").ValueKind);
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("model").ValueKind);
        Assert.Equal("human", execution.GetProperty("startAttribution").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ExecutionCompletion_RejectsInvalidClaimsWithoutCompletingOrAuditing()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executionId = await StartAsync(client, itemId, "\"2\"");
        using var beforeScope = factory.Services.CreateScope();
        var auditLog = beforeScope.ServiceProvider.GetRequiredService<IAuditLog>();
        var auditCount = (await auditLog.ReadAllAsync()).Count;
        var invalidRequests = new (string Body, string Code)[]
        {
            ("""{"outcome":"succeeded","summary":"Attempt passed."}""", "invalid_attribution"),
            ("""{"outcome":"succeeded","summary":"Attempt passed.","attribution":{"kind":"Human"}}""",
                "invalid_attribution"),
            ("""{"outcome":"succeeded","summary":"Attempt passed.","executorId":"11111111-1111-4111-8111-111111111111","attribution":{"kind":"human"}}""",
                "legacy_attribution_not_supported")
        };

        foreach (var (body, code) in invalidRequests)
        {
            using var request = Mutation(HttpMethod.Post,
                $"{Root}/{itemId}/executions/{executionId}/complete", body,
                "\"3\"", includeAttribution: false);
            request.Headers.Remove("X-Cylon-Client");
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
        }

        await AssertStatusAsync(client, itemId, "inProgress");
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("completedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("completionAttribution").ValueKind);
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(auditCount, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>()
            .ReadAllAsync()).Count);
    }

    [Fact]
    public async Task CompletionWithAnotherItemsExecution_LeavesBothAttemptsOpen()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var firstItemId = await CreateItemAsync(client, "First item");
        var secondItemId = await CreateItemAsync(client, "Second item");
        await MarkReadyAsync(client, firstItemId, "\"1\"");
        await MarkReadyAsync(client, secondItemId, "\"1\"");
        var firstExecutionId = await StartAsync(client, firstItemId, "\"2\"");
        var secondExecutionId = await StartAsync(client, secondItemId, "\"2\"");

        using var wrongExecution = Mutation(HttpMethod.Post,
            $"{Root}/{firstItemId}/executions/{secondExecutionId}/complete",
            """{"outcome":"succeeded","summary":"This is the wrong attempt.","attribution":{"kind":"agent","label":"completer"}}""",
            "\"3\"");
        wrongExecution.Headers.Remove("X-Cylon-Client");
        using var response = await client.SendAsync(wrongExecution);
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");

        await AssertStatusAsync(client, firstItemId, "inProgress");
        await AssertStatusAsync(client, secondItemId, "inProgress");
        using var firstHistory = await client.GetAsync($"{Root}/{firstItemId}/executions");
        using var firstJson = await JsonDocument.ParseAsync(await firstHistory.Content.ReadAsStreamAsync());
        Assert.Equal(firstExecutionId,
            Assert.Single(firstJson.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        using var secondHistory = await client.GetAsync($"{Root}/{secondItemId}/executions");
        using var secondJson = await JsonDocument.ParseAsync(await secondHistory.Content.ReadAsStreamAsync());
        Assert.Equal(secondExecutionId,
            Assert.Single(secondJson.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task LegacyPendingExecution_CompletesWithoutItsActorAndPreservesLegacyHistory()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executorId = Guid.NewGuid();
        var executionId = await StartLegacyExecutionAsync(factory, itemId, executorId);

        using var completion = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"Legacy work passed.","attribution":{"kind":"agent","label":"replacement"}}""",
            "\"3\"");
        completion.Headers.Remove("X-Cylon-Client");
        using var response = await client.SendAsync(completion);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(executorId, execution.GetProperty("executorId").GetGuid());
        Assert.Equal("human", execution.GetProperty("executorKind").GetString());
        Assert.Equal("human", execution.GetProperty("startAttribution").GetProperty("kind").GetString());
        Assert.Equal("legacy", execution.GetProperty("startAttribution").GetProperty("source").GetString());
        Assert.Equal("agent", execution.GetProperty("completionAttribution").GetProperty("kind").GetString());
        Assert.Equal("replacement", execution.GetProperty("completionAttribution").GetProperty("label").GetString());
        Assert.Equal("caller", execution.GetProperty("completionAttribution").GetProperty("source").GetString());
    }

    [Fact]
    public async Task FrozenSchemaV6Fixture_ResetsKnowledgeAndPreservesLegacyHistoryThroughHttp()
    {
        using var factory = new ApiFactory();
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                         $"Data Source={factory.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql"));
            await command.ExecuteNonQueryAsync();
        }

        using var client = factory.CreateClient();
        var planId = Guid.Parse("10000000-0000-4000-8000-000000000001");
        var activeItemId = Guid.Parse("20000000-0000-4000-8000-000000000001");
        var pendingReviewItemId = Guid.Parse("20000000-0000-4000-8000-000000000002");
        var historicalReviewItemId = Guid.Parse("20000000-0000-4000-8000-000000000003");
        var activeExecutionId = Guid.Parse("30000000-0000-4000-8000-000000000001");
        var pendingReviewExecutionId = Guid.Parse("30000000-0000-4000-8000-000000000002");
        var historicalReviewId = Guid.Parse("40000000-0000-4000-8000-000000000001");
        var historicalActorId = Guid.Parse("12000000-0000-4000-8000-000000000003");
        var historicalPlanAgreementAt = DateTimeOffset.Parse("2026-11-07T10:00:00+00:00");
        var historicalPlanCreatedAt = DateTimeOffset.Parse("2026-11-07T09:00:00+00:00");
        var historicalExecutionStartedAt = DateTimeOffset.Parse("2026-11-07T10:10:00+00:00");
        var historicalReviewAt = DateTimeOffset.Parse("2026-11-07T10:40:00+00:00");

        using (var response = await client.GetAsync($"/api/plans/{planId}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\"7\"", response.Headers.ETag?.Tag);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var plan = json.RootElement;
            Assert.Equal(planId, plan.GetProperty("id").GetGuid());
            Assert.Equal("agreed", plan.GetProperty("status").GetString());
            Assert.Equal(7, plan.GetProperty("version").GetInt32());
            Assert.Equal(4, plan.GetProperty("revision").GetInt32());
            Assert.Equal(4, plan.GetProperty("agreedRevision").GetInt32());
            Assert.Equal(Guid.Parse("11000000-0000-4000-8000-000000000001"),
                plan.GetProperty("agreedBy").GetGuid());
            Assert.Equal(historicalPlanCreatedAt, plan.GetProperty("createdAt").GetDateTimeOffset());
            Assert.Equal(historicalPlanAgreementAt, plan.GetProperty("agreedAt").GetDateTimeOffset());
            Assert.Equal(historicalPlanAgreementAt, plan.GetProperty("updatedAt").GetDateTimeOffset());
            var attribution = plan.GetProperty("agreementAttribution");
            Assert.Equal("unknown", attribution.GetProperty("kind").GetString());
            Assert.Equal("legacy", attribution.GetProperty("source").GetString());
        }

        using (var response = await client.GetAsync(
                   "/api/knowledge/documents/by-reference?reference=concept%3Alegacy-migration"))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using (var response = await client.GetAsync($"{Root}/{activeItemId}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\"4\"", response.Headers.ETag?.Tag);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Equal("inProgress", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("difficulty").ValueKind);
            Assert.Equal(3, json.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(activeExecutionId, json.RootElement.GetProperty("currentExecutionId").GetGuid());
            Assert.Equal(DateTimeOffset.Parse("2026-11-07T09:10:00+00:00"),
                json.RootElement.GetProperty("createdAt").GetDateTimeOffset());
            Assert.Equal(historicalExecutionStartedAt, json.RootElement.GetProperty("updatedAt").GetDateTimeOffset());
        }

        var activeHistory = await ReadSingleExecutionAsync(client, activeItemId);
        Assert.Equal(activeExecutionId, activeHistory.GetProperty("id").GetGuid());
        Assert.Equal(3, activeHistory.GetProperty("attemptNumber").GetInt32());
        Assert.Equal(Guid.Parse("12000000-0000-4000-8000-000000000001"),
            activeHistory.GetProperty("executorId").GetGuid());
        Assert.Equal("legacy-provider", activeHistory.GetProperty("provider").GetString());
        Assert.Equal("legacy-model", activeHistory.GetProperty("model").GetString());
        Assert.Equal(historicalExecutionStartedAt, activeHistory.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal("agent", activeHistory.GetProperty("startAttribution").GetProperty("kind").GetString());
        Assert.Equal("legacy", activeHistory.GetProperty("startAttribution").GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, activeHistory.GetProperty("completedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, activeHistory.GetProperty("completionAttribution").ValueKind);

        using (var response = await client.GetAsync($"{Root}/{pendingReviewItemId}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("\"5\"", response.Headers.ETag?.Tag);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Equal("awaitingReview", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(pendingReviewExecutionId, json.RootElement.GetProperty("currentExecutionId").GetGuid());
        }

        var pendingReviewExecution = await ReadSingleExecutionAsync(client, pendingReviewItemId);
        Assert.Equal(pendingReviewExecutionId, pendingReviewExecution.GetProperty("id").GetGuid());
        Assert.Equal(1, pendingReviewExecution.GetProperty("attemptNumber").GetInt32());
        Assert.Equal("legacy-provider", pendingReviewExecution.GetProperty("provider").GetString());
        Assert.Equal("legacy-review-model", pendingReviewExecution.GetProperty("model").GetString());
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:15:00+00:00"),
            pendingReviewExecution.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:20:00+00:00"),
            pendingReviewExecution.GetProperty("completedAt").GetDateTimeOffset());
        Assert.Equal("unknown",
            pendingReviewExecution.GetProperty("completionAttribution").GetProperty("kind").GetString());
        Assert.Equal("legacy",
            pendingReviewExecution.GetProperty("completionAttribution").GetProperty("source").GetString());

        var historicalAudit = await ReadAuditAsync(factory);
        Assert.Equal(3, historicalAudit.Count);
        Assert.Contains(historicalAudit, entry =>
            entry.AggregateId == planId
            && entry.SchemaVersion == 1
            && entry.SerializedPayload.Contains("\"AgreedRevision\":4", StringComparison.Ordinal));
        Assert.Contains(historicalAudit, entry =>
            entry.AggregateId == activeExecutionId
            && entry.SerializedPayload.Contains("\"Provider\":\"legacy-provider\"", StringComparison.Ordinal)
            && entry.SerializedPayload.Contains("\"Model\":\"legacy-model\"", StringComparison.Ordinal));
        Assert.Contains(historicalAudit, entry =>
            entry.AggregateId == historicalReviewId
            && entry.SerializedPayload.Contains("\"IsSelfReview\":true", StringComparison.Ordinal));

        using (var completion = Mutation(HttpMethod.Post,
                   $"{Root}/{activeItemId}/executions/{activeExecutionId}/complete",
                   """{"outcome":"succeeded","summary":"Legacy attempt completed through HTTP.","attribution":{"kind":"agent","label":"V1 completer"}}""",
                   "\"4\""))
        using (var response = await client.SendAsync(completion))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using (var review = Mutation(HttpMethod.Post,
                   $"{Root}/{pendingReviewItemId}/executions/{pendingReviewExecutionId}/review/success",
                   """{"criterionResults":[{"criterionId":"21000000-0000-4000-8000-000000000002","passed":true}],"attribution":{"kind":"human","label":"V1 reviewer"}}""",
                   "\"5\""))
        using (var response = await client.SendAsync(review))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var activeAfterCompletion = await ReadSingleExecutionAsync(client, activeItemId);
        Assert.Equal(activeExecutionId, activeAfterCompletion.GetProperty("id").GetGuid());
        Assert.Equal(3, activeAfterCompletion.GetProperty("attemptNumber").GetInt32());
        Assert.Equal(historicalExecutionStartedAt, activeAfterCompletion.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal("legacy-provider", activeAfterCompletion.GetProperty("provider").GetString());
        Assert.Equal("legacy-model", activeAfterCompletion.GetProperty("model").GetString());
        Assert.Equal("V1 completer",
            activeAfterCompletion.GetProperty("completionAttribution").GetProperty("label").GetString());
        Assert.Equal("caller",
            activeAfterCompletion.GetProperty("completionAttribution").GetProperty("source").GetString());

        using (var response = await client.GetAsync($"{Root}/{activeItemId}"))
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Equal("awaitingReview", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, json.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(activeExecutionId, json.RootElement.GetProperty("currentExecutionId").GetGuid());
        }

        var newReview = await ReadSingleReviewAsync(client, pendingReviewItemId);
        Assert.Equal(JsonValueKind.Null, newReview.GetProperty("reviewerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, newReview.GetProperty("isSelfReview").ValueKind);
        Assert.Equal("V1 reviewer", newReview.GetProperty("reviewAttribution").GetProperty("label").GetString());
        Assert.Equal("caller", newReview.GetProperty("reviewAttribution").GetProperty("source").GetString());
        var newReviewCriterion = Assert.Single(newReview.GetProperty("criterionResults").EnumerateArray());
        Assert.Equal(Guid.Parse("21000000-0000-4000-8000-000000000002"),
            newReviewCriterion.GetProperty("criterionId").GetGuid());
        Assert.True(newReviewCriterion.GetProperty("passed").GetBoolean());
        var pendingReviewAfterReview = await ReadSingleExecutionAsync(client, pendingReviewItemId);
        Assert.Equal(pendingReviewExecutionId, pendingReviewAfterReview.GetProperty("id").GetGuid());
        Assert.Equal(1, pendingReviewAfterReview.GetProperty("attemptNumber").GetInt32());
        Assert.Equal("legacy-provider", pendingReviewAfterReview.GetProperty("provider").GetString());
        Assert.Equal("legacy-review-model", pendingReviewAfterReview.GetProperty("model").GetString());
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:15:00+00:00"),
            pendingReviewAfterReview.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:20:00+00:00"),
            pendingReviewAfterReview.GetProperty("completedAt").GetDateTimeOffset());
        Assert.Equal("unknown",
            pendingReviewAfterReview.GetProperty("completionAttribution").GetProperty("kind").GetString());
        using (var response = await client.GetAsync($"{Root}/{pendingReviewItemId}"))
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Equal("done", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(6, json.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());
        }

        using (var response = await client.GetAsync($"{Root}/{historicalReviewItemId}/reviews"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var oldReview = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(historicalReviewId, oldReview.GetProperty("id").GetGuid());
            Assert.Equal(historicalActorId, oldReview.GetProperty("executorId").GetGuid());
            Assert.Equal(historicalActorId, oldReview.GetProperty("reviewerId").GetGuid());
            Assert.True(oldReview.GetProperty("isSelfReview").GetBoolean());
            Assert.Equal(historicalReviewAt, oldReview.GetProperty("reviewedAt").GetDateTimeOffset());
        }

        var finalAudit = await ReadAuditAsync(factory);
        foreach (var oldEntry in historicalAudit)
            Assert.Equal(oldEntry, Assert.Single(finalAudit, entry => entry.EntryId == oldEntry.EntryId));

        using var actorConnection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={factory.DatabasePath};Pooling=False");
        await actorConnection.OpenAsync();
        await using var actorCount = actorConnection.CreateCommand();
        actorCount.CommandText = "SELECT COUNT(*) FROM work_actors";
        Assert.Equal(0L, await actorCount.ExecuteScalarAsync());
    }

    [Fact]
    public async Task CompletedLegacyExecutionHistory_UsesUnknownCompletionAttribution()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executorId = Guid.NewGuid();
        var executionId = await StartLegacyExecutionAsync(factory, itemId, executorId);
        await CompleteLegacyExecutionAsync(factory, itemId, executionId, executorId);

        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var json = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(executorId, execution.GetProperty("executorId").GetGuid());
        Assert.Equal("human", execution.GetProperty("startAttribution").GetProperty("kind").GetString());
        Assert.Equal("legacy", execution.GetProperty("startAttribution").GetProperty("source").GetString());
        Assert.Equal("unknown", execution.GetProperty("completionAttribution").GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("completionAttribution").GetProperty("label").ValueKind);
        Assert.Equal("legacy", execution.GetProperty("completionAttribution").GetProperty("source").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionAndReview_AuditFailureRollsBackEveryAggregate(bool review)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executionId = await StartAsync(client, itemId, "\"2\"");
        if (review)
            await CompleteAsync(client, itemId, executionId, "\"3\"");
        using var beforeScope = factory.Services.CreateScope();
        var auditCount = (await beforeScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync()).Count;
        using var failingFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddScoped<IAuditLog, FailingAuditLog>()));
        using var failingClient = failingFactory.CreateClient();
        using var request = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/{(review ? "review/success" : "complete")}",
            review
                ? """{"criterionResults":[],"attribution":{"kind":"agent","label":"auditor"}}"""
                : """{"outcome":"succeeded","summary":"Passed"}""",
            review ? "\"4\"" : "\"3\"");
        using var failed = await failingClient.SendAsync(request);
        await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");

        await AssertStatusAsync(client, itemId, review ? "awaitingReview" : "inProgress");
        using var item = await client.GetAsync($"{Root}/{itemId}");
        Assert.Equal(review ? "\"4\"" : "\"3\"", item.Headers.ETag!.ToString());
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var attempt = Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(review ? "succeeded" : null, attempt.GetProperty("outcome").GetString());
        using var reviews = await client.GetAsync($"{Root}/{itemId}/reviews");
        using var reviewsJson = await JsonDocument.ParseAsync(await reviews.Content.ReadAsStreamAsync());
        Assert.Empty(reviewsJson.RootElement.GetProperty("items").EnumerateArray());
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(auditCount, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync()).Count);
    }

    [Fact]
    public async Task SuccessfulExecution_CanBeReviewedAndInspected()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        var criterionId = Guid.NewGuid();

        using var criteria = Mutation(HttpMethod.Put, $"{Root}/{itemId}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"The change works","verificationMethod":"manual"}]}""",
            "\"1\"");
        using var criteriaResponse = await client.SendAsync(criteria);
        Assert.Equal(HttpStatusCode.OK, criteriaResponse.StatusCode);

        using var ready = Mutation(HttpMethod.Post, $"{Root}/{itemId}/ready", "{}", "\"2\"");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        var executionId = await StartAsync(client, itemId, "\"3\"");

        using var complete = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"The change passed."}""", "\"4\"");
        using var completeResponse = await client.SendAsync(complete);
        Assert.Equal(HttpStatusCode.OK, completeResponse.StatusCode);

        using var review = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/review/success",
            $$$"""{"criterionResults":[{"criterionId":"{{{criterionId}}}","passed":true}],"attribution":{"kind":"agent","label":"reviewer"}}""",
            "\"5\"");
        using var reviewResponse = await client.SendAsync(review);
        Assert.Equal(HttpStatusCode.OK, reviewResponse.StatusCode);

        using var itemResponse = await client.GetAsync($"{Root}/{itemId}");
        Assert.Equal(HttpStatusCode.OK, itemResponse.StatusCode);
        using var itemJson = await JsonDocument.ParseAsync(await itemResponse.Content.ReadAsStreamAsync());
        Assert.Equal("done", itemJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(6, itemJson.RootElement.GetProperty("version").GetInt32());

        using var executionHistory = await client.GetAsync($"{Root}/{itemId}/executions");
        Assert.Equal(HttpStatusCode.OK, executionHistory.StatusCode);
        using var executionsJson = await JsonDocument.ParseAsync(await executionHistory.Content.ReadAsStreamAsync());
        var execution = Assert.Single(executionsJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(executionId, execution.GetProperty("id").GetGuid());
        Assert.Equal("succeeded", execution.GetProperty("outcome").GetString());
        Assert.Equal("The change passed.", execution.GetProperty("summary").GetString());

        using var reviewHistory = await client.GetAsync($"{Root}/{itemId}/reviews");
        Assert.Equal(HttpStatusCode.OK, reviewHistory.StatusCode);
        using var reviewsJson = await JsonDocument.ParseAsync(await reviewHistory.Content.ReadAsStreamAsync());
        var recordedReview = Assert.Single(reviewsJson.RootElement.GetProperty("items").EnumerateArray());
        var criterion = Assert.Single(recordedReview.GetProperty("criterionResults").EnumerateArray());
        Assert.Equal(criterionId, criterion.GetProperty("criterionId").GetGuid());
        Assert.Equal("The change works", criterion.GetProperty("description").GetString());
        Assert.True(criterion.GetProperty("passed").GetBoolean());
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task CallerReviews_KeepThreeClaimsSeparateForEveryReviewRoute(string reviewerKind)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var successfulItem = await CreateItemAsync(client, "Successful review");
        await MarkReadyAsync(client, successfulItem, "\"1\"");
        var successfulExecution = await StartWithAttributionAsync(
            client, successfulItem, "\"2\"", "human", "shared label");
        await CompleteWithAttributionAsync(
            client, successfulItem, successfulExecution, "\"3\"", "succeeded", "agent", "shared label");
        using (var review = AttributedMutation(
            HttpMethod.Post,
            $"{Root}/{successfulItem}/executions/{successfulExecution}/review/success",
            """{"criterionResults":[]}""", "\"4\"", reviewerKind, "shared label"))
        using (var response = await client.SendAsync(review))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var successfulReview = await ReadSingleReviewAsync(client, successfulItem);
        AssertReviewClaims(successfulReview, reviewerKind);
        var successfulAttempt = await ReadSingleExecutionAsync(client, successfulItem);
        Assert.Equal("human", successfulAttempt.GetProperty("startAttribution").GetProperty("kind").GetString());
        Assert.Equal("agent", successfulAttempt.GetProperty("completionAttribution").GetProperty("kind").GetString());
        Assert.Equal("shared label", successfulAttempt.GetProperty("startAttribution").GetProperty("label").GetString());
        Assert.Equal("shared label", successfulAttempt.GetProperty("completionAttribution").GetProperty("label").GetString());
        await AssertStatusAsync(client, successfulItem, "done");
        using (var beforeDuplicateScope = factory.Services.CreateScope())
        {
            var beforeDuplicate = (await beforeDuplicateScope.ServiceProvider
                .GetRequiredService<IAuditLog>().ReadAllAsync()).Count;
            using var duplicate = AttributedMutation(
                HttpMethod.Post,
                $"{Root}/{successfulItem}/executions/{successfulExecution}/review/success",
                """{"criterionResults":[]}""", "\"5\"", reviewerKind, "shared label");
            using var duplicateResponse = await client.SendAsync(duplicate);
            await AssertProblemAsync(duplicateResponse, HttpStatusCode.BadRequest, "invalid_request");
            var reviewsAfterDuplicate = await ReadSingleReviewAsync(client, successfulItem);
            AssertReviewClaims(reviewsAfterDuplicate, reviewerKind);
            using var afterDuplicateScope = factory.Services.CreateScope();
            Assert.Equal(beforeDuplicate, (await afterDuplicateScope.ServiceProvider
                .GetRequiredService<IAuditLog>().ReadAllAsync()).Count);
        }

        var failedItem = await CreateItemAsync(client, "Failed review");
        await MarkReadyAsync(client, failedItem, "\"1\"");
        var failedExecution = await StartWithAttributionAsync(
            client, failedItem, "\"2\"", "human", "shared label");
        await CompleteWithAttributionAsync(
            client, failedItem, failedExecution, "\"3\"", "failed", "agent", "shared label");
        using (var review = AttributedMutation(
            HttpMethod.Post,
            $"{Root}/{failedItem}/executions/{failedExecution}/review/failure",
            """{"recoveryDecision":"retry","cause":"Failure","recommendation":"Retry"}""",
            "\"4\"", reviewerKind, null))
        using (var response = await client.SendAsync(review))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var failedReview = await ReadSingleReviewAsync(client, failedItem);
        AssertReviewClaims(failedReview, reviewerKind, expectedLabel: null);
        Assert.Equal("retry", failedReview.GetProperty("recoveryDecision").GetString());
        await AssertStatusAsync(client, failedItem, "ready");

        var recoveryItem = await CreateItemAsync(client, "Recovery review");
        await MarkReadyAsync(client, recoveryItem, "\"1\"");
        var recoveryExecution = await StartWithAttributionAsync(
            client, recoveryItem, "\"2\"", "human", "shared label");
        await CompleteWithAttributionAsync(
            client, recoveryItem, recoveryExecution, "\"3\"", "failed", "agent", "shared label");
        var childReference = Guid.NewGuid();
        using (var review = AttributedMutation(
            HttpMethod.Post,
            $"{Root}/{recoveryItem}/executions/{recoveryExecution}/review/decompose",
            $$"""
            {"cause":"Failure","recommendation":"Split the work","recoveryReason":"Clear recovery",
            "resolutionIsClear":true,"children":[{"id":"{{childReference}}","parentId":"{{recoveryItem}}",
            "title":"Recovery child","description":"Complete the recovery","kind":"general","difficulty":"low","dependencies":[],"verificationCriteria":[]}]}
            """,
            "\"4\"", reviewerKind, "shared label"))
        using (var response = await client.SendAsync(review))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var recoveryReview = await ReadSingleReviewAsync(client, recoveryItem);
        AssertReviewClaims(recoveryReview, reviewerKind);
        Assert.Equal("decompose", recoveryReview.GetProperty("recoveryDecision").GetString());
        Assert.Single(recoveryReview.GetProperty("recoveryChildIds").EnumerateArray());
        await AssertStatusAsync(client, recoveryItem, "ready");
    }

    [Fact]
    public async Task ReviewEndpoints_RejectMissingInvalidAndObsoleteAttributionWithoutWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        var executionId = await StartAsync(client, itemId, "\"2\"");
        await CompleteAsync(client, itemId, executionId, "\"3\"");
        using var auditScope = factory.Services.CreateScope();
        var auditLog = auditScope.ServiceProvider.GetRequiredService<IAuditLog>();
        var auditCount = (await auditLog.ReadAllAsync()).Count;

        var requests = new[]
        {
            (Path: "review/success", Body: """{"criterionResults":[]}"""),
            (Path: "review/failure", Body: """{"recoveryDecision":"retry","cause":"Failure","recommendation":"Retry"}"""),
            (Path: "review/decompose", Body: $$"""{"cause":"Failure","recommendation":"Split","recoveryReason":"Clear","resolutionIsClear":true,"children":[{"id":"{{Guid.NewGuid()}}","parentId":"{{itemId}}","title":"Child","description":"Recover","kind":"general","dependencies":[],"verificationCriteria":[]}]}""")
        };

        foreach (var (path, body) in requests)
        {
            using (var missing = Mutation(HttpMethod.Post,
                $"{Root}/{itemId}/executions/{executionId}/{path}", body, "\"4\""))
            using (var response = await client.SendAsync(missing))
                await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");

            var invalid = AddJsonProperty(body, "attribution", new JsonObject { ["kind"] = "Human" });
            using (var malformed = Mutation(HttpMethod.Post,
                $"{Root}/{itemId}/executions/{executionId}/{path}", invalid, "\"4\""))
            using (var response = await client.SendAsync(malformed))
                await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        }

        var obsoleteRequests = new[]
        {
            ("review/success", requests[0].Body, "actorId", false),
            ("review/failure", requests[1].Body, "executorId", true),
            ("review/decompose", requests[2].Body, "reviewerId", false),
            ("review/decompose", requests[2].Body, "agreedBy", true)
        };
        foreach (var (path, body, property, includeAttribution) in obsoleteRequests)
        {
            var requestBody = AddJsonProperty(body, property,
                JsonValue.Create("11111111-1111-4111-8111-111111111111"),
                includeAttribution ? new JsonObject { ["kind"] = "agent", ["label"] = "reviewer" } : null);
            using var request = Mutation(HttpMethod.Post,
                $"{Root}/{itemId}/executions/{executionId}/{path}", requestBody, "\"4\"");
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
        }

        var nestedLegacy = JsonNode.Parse(requests[2].Body)!.AsObject();
        nestedLegacy["attribution"] = new JsonObject { ["kind"] = "human" };
        nestedLegacy["children"]!.AsArray()[0]!["reviewerId"] =
            JsonValue.Create("11111111-1111-4111-8111-111111111111");
        using (var request = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/review/decompose", nestedLegacy.ToJsonString(), "\"4\""))
        using (var response = await client.SendAsync(request))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");

        await AssertStatusAsync(client, itemId, "awaitingReview");
        using var history = await client.GetAsync($"{Root}/{itemId}/reviews");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Empty(historyJson.RootElement.GetProperty("items").EnumerateArray());
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(auditCount, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>()
            .ReadAllAsync()).Count);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("abandoned")]
    public async Task FailedAttempts_UnresolvedReviewBlocksAndSupportsUnblockAndCancel(string outcome)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");

        var firstExecutionId = await StartAsync(client, itemId, "\"2\"");

        using var firstComplete = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{firstExecutionId}/complete",
            """{"outcome":"failed","summary":"The test failed."}""", "\"3\"");
        using var firstCompleteResponse = await client.SendAsync(firstComplete);
        Assert.Equal(HttpStatusCode.OK, firstCompleteResponse.StatusCode);

        using var prematureRetry = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"4\"");
        using var prematureRetryResponse = await client.SendAsync(prematureRetry);
        await AssertProblemAsync(prematureRetryResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var retryReview = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{firstExecutionId}/review/failure",
            """{"recoveryDecision":"retry","cause":"A defect blocked the test","recommendation":"Correct the defect","attribution":{"kind":"human","label":"retry reviewer"}}""",
            "\"4\"");
        using var retryReviewResponse = await client.SendAsync(retryReview);
        Assert.Equal(HttpStatusCode.OK, retryReviewResponse.StatusCode);
        await MarkReadyStatusAsync(client, itemId, "ready");

        var secondExecutionId = await StartAsync(client, itemId, "\"5\"");

        using var secondComplete = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{secondExecutionId}/complete",
            $$"""{"outcome":"{{outcome}}","summary":"The attempt discovered a blocker."}""", "\"6\"");
        using var secondCompleteResponse = await client.SendAsync(secondComplete);
        Assert.Equal(HttpStatusCode.OK, secondCompleteResponse.StatusCode);
        await AssertStatusAsync(client, itemId, "awaitingReview");

        using var unresolvedReview = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{secondExecutionId}/review/failure",
            """{"recoveryDecision":"unresolved","cause":"The issue remains","recommendation":"Investigate the cause","recoveryReason":"External input is missing","attribution":{"kind":"agent","label":"block reviewer"}}""",
            "\"7\"");
        using var unresolvedReviewResponse = await client.SendAsync(unresolvedReview);
        Assert.Equal(HttpStatusCode.OK, unresolvedReviewResponse.StatusCode);
        await MarkReadyStatusAsync(client, itemId, "blocked");
        using var blockedItem = await client.GetAsync($"{Root}/{itemId}");
        using var blockedJson = await JsonDocument.ParseAsync(await blockedItem.Content.ReadAsStreamAsync());
        Assert.Equal(8, blockedJson.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, blockedJson.RootElement.GetProperty("currentExecutionId").ValueKind);
        using var blockedRetry = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"8\"");
        using var blockedRetryResponse = await client.SendAsync(blockedRetry);
        await AssertProblemAsync(blockedRetryResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var unblock = Mutation(HttpMethod.Post, $"{Root}/{itemId}/unblock", "{}", "\"8\"");
        using var unblockResponse = await client.SendAsync(unblock);
        Assert.Equal(HttpStatusCode.OK, unblockResponse.StatusCode);
        await AssertStatusAsync(client, itemId, "ready");

        using var cancel = Mutation(HttpMethod.Post, $"{Root}/{itemId}/cancel",
            """{"reason":"The operator stopped the work"}""", "\"9\"");
        using var cancelResponse = await client.SendAsync(cancel);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        await MarkReadyStatusAsync(client, itemId, "cancelled");

        using var executions = await client.GetAsync($"{Root}/{itemId}/executions");
        using var executionsJson = await JsonDocument.ParseAsync(await executions.Content.ReadAsStreamAsync());
        Assert.Equal(2, executionsJson.RootElement.GetProperty("items").GetArrayLength());

        using var reviews = await client.GetAsync($"{Root}/{itemId}/reviews");
        using var reviewsJson = await JsonDocument.ParseAsync(await reviews.Content.ReadAsStreamAsync());
        Assert.Equal(2, reviewsJson.RootElement.GetProperty("items").GetArrayLength());
        var unresolved = Assert.Single(reviewsJson.RootElement.GetProperty("items").EnumerateArray(),
            review => review.GetProperty("executionId").GetGuid() == secondExecutionId);
        Assert.Equal("unresolved", unresolved.GetProperty("recoveryDecision").GetString());
        Assert.Equal(outcome, unresolved.GetProperty("executionOutcome").GetString());
        Assert.Equal("The issue remains", unresolved.GetProperty("cause").GetString());
        Assert.Equal("Investigate the cause", unresolved.GetProperty("recommendation").GetString());
        Assert.Equal("External input is missing", unresolved.GetProperty("recoveryReason").GetString());
        using var auditScope = factory.Services.CreateScope();
        var audit = await auditScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAsync(itemId);
        Assert.Contains(audit, entry => entry.EventType == "Cylon.Domain.WorkReviews.WorkItemReviewRecorded"
            && entry.AggregateVersion == 8);
        Assert.Contains(audit, entry => entry.EventType == "Cylon.Domain.WorkItems.WorkItemUnblocked"
            && entry.AggregateVersion == 9);
    }

    [Fact]
    public async Task StartWithUnfinishedDependency_LeavesItemReady()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var dependencyId = await CreateItemAsync(client, "Dependency");
        var itemId = await CreateItemAsync(client, "Dependent");

        using var dependencies = Mutation(HttpMethod.Put, $"{Root}/{itemId}/dependencies",
            $$"""{"dependencies":["{{dependencyId}}"]}""", "\"1\"");
        using var dependenciesResponse = await client.SendAsync(dependencies);
        Assert.Equal(HttpStatusCode.OK, dependenciesResponse.StatusCode);
        await MarkReadyAsync(client, itemId, "\"2\"");

        using var start = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"3\"");
        using var startResponse = await client.SendAsync(start);
        await AssertProblemAsync(startResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var itemResponse = await client.GetAsync($"{Root}/{itemId}");
        using var itemJson = await JsonDocument.ParseAsync(await itemResponse.Content.ReadAsStreamAsync());
        Assert.Equal("ready", itemJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(3, itemJson.RootElement.GetProperty("version").GetInt32());
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Empty(historyJson.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task StaleCompletion_DoesNotChangeItemExecutionOrAudit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");

        using var start = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"2\"");
        using var startResponse = await client.SendAsync(start);
        var executionId = await ReadIdAsync(startResponse);
        using var beforeScope = factory.Services.CreateScope();
        var auditLog = beforeScope.ServiceProvider.GetRequiredService<IAuditLog>();
        var auditCount = (await auditLog.ReadAllAsync()).Count;

        using var staleComplete = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"This stale write must fail."}""", "\"2\"");
        using var staleResponse = await client.SendAsync(staleComplete);
        await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        using var itemResponse = await client.GetAsync($"{Root}/{itemId}");
        using var itemJson = await JsonDocument.ParseAsync(await itemResponse.Content.ReadAsStreamAsync());
        Assert.Equal("inProgress", itemJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(3, itemJson.RootElement.GetProperty("version").GetInt32());
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var execution = Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, execution.GetProperty("outcome").ValueKind);
        using var afterScope = factory.Services.CreateScope();
        Assert.Equal(auditCount, (await afterScope.ServiceProvider.GetRequiredService<IAuditLog>()
            .ReadAllAsync()).Count);
    }

    [Fact]
    public async Task SuccessfulReview_RequiresClosedChildrenAndTheRatedParentsOwnCriteria()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client, "Parent", difficulty: "veryHigh");
        var criterionId = Guid.NewGuid();
        using var criteria = Mutation(HttpMethod.Put, $"{Root}/{parentId}/verification-criteria",
            $$"""
            {"verificationCriteria":[{"id":"{{criterionId}}","description":"Verify the combined outcome",
            "verificationMethod":"manual"}]}
            """, "\"1\"");
        using var criteriaResponse = await client.SendAsync(criteria);
        Assert.Equal(HttpStatusCode.OK, criteriaResponse.StatusCode);

        using var decompose = Mutation(HttpMethod.Post, $"{Root}/{parentId}/decomposition",
            $$$"""
            {"children":[{"referenceId":"{{{Guid.NewGuid()}}}","parentId":"{{{parentId}}}",
            "title":"Low child","description":"First part","kind":"general","difficulty":"low",
            "dependencies":[],"verificationCriteria":[]},
            {"referenceId":"{{{Guid.NewGuid()}}}","parentId":"{{{parentId}}}",
            "title":"Medium child","description":"Second part","kind":"general","difficulty":"medium",
            "dependencies":[],"verificationCriteria":[]}],"attribution":{"kind":"agent"}}
            """, "\"2\"");
        using var decomposeResponse = await client.SendAsync(decompose);
        Assert.Equal(HttpStatusCode.OK, decomposeResponse.StatusCode);
        using var childrenJson = await JsonDocument.ParseAsync(await decomposeResponse.Content.ReadAsStreamAsync());
        var childIds = childrenJson.RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        var ratings = await Task.WhenAll(childIds.Select(async childId =>
        {
            using var child = await client.GetAsync($"{Root}/{childId}");
            using var json = await JsonDocument.ParseAsync(await child.Content.ReadAsStreamAsync());
            return json.RootElement.GetProperty("difficulty").GetString();
        }));
        Assert.Collection(ratings, rating => Assert.Equal("low", rating), rating => Assert.Equal("medium", rating));

        await MarkReadyAsync(client, parentId, "\"3\"");
        var parentExecutionId = await StartAsync(client, parentId, "\"4\"");
        await CompleteAsync(client, parentId, parentExecutionId, "\"5\"");
        var reviewPath = $"{Root}/{parentId}/executions/{parentExecutionId}/review/success";
        var passingReview = $$$"""
            {"criterionResults":[{"criterionId":"{{{criterionId}}}","passed":true}],"attribution":{"kind":"agent"}}
            """;
        using var prematureReview = Mutation(HttpMethod.Post, reviewPath, passingReview, "\"6\"");
        using var prematureResponse = await client.SendAsync(prematureReview);
        await AssertProblemAsync(prematureResponse, HttpStatusCode.BadRequest, "invalid_request");
        await AssertStatusAsync(client, parentId, "awaitingReview");
        using var emptyReviews = await client.GetAsync($"{Root}/{parentId}/reviews");
        using var emptyReviewsJson = await JsonDocument.ParseAsync(await emptyReviews.Content.ReadAsStreamAsync());
        Assert.Empty(emptyReviewsJson.RootElement.GetProperty("items").EnumerateArray());

        foreach (var childId in childIds)
        {
            await MarkReadyAsync(client, childId, "\"1\"");
            var childExecutionId = await StartAsync(client, childId, "\"2\"");
            await CompleteAsync(client, childId, childExecutionId, "\"3\"");
            using var childReview = Mutation(HttpMethod.Post,
                $"{Root}/{childId}/executions/{childExecutionId}/review/success",
                """{"criterionResults":[],"attribution":{"kind":"agent","label":"child reviewer"}}""", "\"4\"");
            using var childReviewResponse = await client.SendAsync(childReview);
            Assert.Equal(HttpStatusCode.OK, childReviewResponse.StatusCode);
        }

        using var missingCriterion = Mutation(HttpMethod.Post, reviewPath,
            """{"criterionResults":[],"attribution":{"kind":"agent"}}""", "\"6\"");
        using var missingCriterionResponse = await client.SendAsync(missingCriterion);
        await AssertProblemAsync(missingCriterionResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var parentReview = Mutation(HttpMethod.Post, reviewPath, passingReview, "\"6\"");
        using var parentReviewResponse = await client.SendAsync(parentReview);
        Assert.Equal(HttpStatusCode.OK, parentReviewResponse.StatusCode);
        using var parent = await client.GetAsync($"{Root}/{parentId}");
        using var parentJson = await JsonDocument.ParseAsync(await parent.Content.ReadAsStreamAsync());
        Assert.Equal("done", parentJson.RootElement.GetProperty("status").GetString());
        Assert.Equal("veryHigh", parentJson.RootElement.GetProperty("difficulty").GetString());
    }

    [Fact]
    public async Task Start_AuditFailureRollsBackItemAndExecutionTogether()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        await MarkReadyAsync(client, itemId, "\"1\"");
        using var failingFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddScoped<IAuditLog, FailingAuditLog>()));
        using var failingClient = failingFactory.CreateClient();

        using var start = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", "\"2\"");
        using var failedResponse = await failingClient.SendAsync(start);
        await AssertProblemAsync(failedResponse, HttpStatusCode.InternalServerError, "internal_error");

        using var itemResponse = await client.GetAsync($"{Root}/{itemId}");
        using var itemJson = await JsonDocument.ParseAsync(await itemResponse.Content.ReadAsStreamAsync());
        Assert.Equal("ready", itemJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, itemJson.RootElement.GetProperty("version").GetInt32());
        using var history = await client.GetAsync($"{Root}/{itemId}/executions");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Empty(historyJson.RootElement.GetProperty("items").EnumerateArray());
    }

    private static async Task<Guid> CreateItemAsync(
        HttpClient client, string title = "Lifecycle item", string? difficulty = "low")
    {
        using var response = await client.SendAsync(Mutation(HttpMethod.Post, Root,
            $$"""{"title":"{{title}}","description":"Lifecycle test","kind":"general","difficulty":{{JsonSerializer.Serialize(difficulty)}}}""", includeVersion: false));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadIdAsync(response);
    }

    private static async Task MarkReadyAsync(HttpClient client, Guid itemId, string version)
    {
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/ready", "{}", version);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task MarkReadyStatusAsync(HttpClient client, Guid itemId, string expectedStatus)
    {
        using var response = await client.GetAsync($"{Root}/{itemId}");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(expectedStatus, json.RootElement.GetProperty("status").GetString());
    }

    private static async Task AssertStatusAsync(HttpClient client, Guid itemId, string expectedStatus)
    {
        using var response = await client.GetAsync($"{Root}/{itemId}");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(expectedStatus, json.RootElement.GetProperty("status").GetString());
    }

    private static async Task<Guid> StartAsync(HttpClient client, Guid itemId, string version)
    {
        using var request = Mutation(HttpMethod.Post, $"{Root}/{itemId}/executions", "{}", version);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadIdAsync(response);
    }

    private static async Task<Guid> StartWithAttributionAsync(
        HttpClient client, Guid itemId, string version, string kind, string label)
    {
        using var request = AttributedMutation(HttpMethod.Post, $"{Root}/{itemId}/executions",
            "{}", version, kind, label);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadIdAsync(response);
    }

    private static async Task CompleteWithAttributionAsync(
        HttpClient client,
        Guid itemId,
        Guid executionId,
        string version,
        string outcome,
        string kind,
        string label)
    {
        using var request = AttributedMutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            $$"""{"outcome":"{{outcome}}","summary":"Attempt result"}""", version, kind, label);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> StartLegacyExecutionAsync(ApiFactory factory, Guid itemId, Guid executorId)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var executions = services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        var actorResult = WorkActor.New(new WorkActorId(executorId), Cylon.Domain.WorkActors.WorkActorKind.Human,
            "Former executor", null, 1, true);
        Assert.True(actorResult.IsSuccessGetValue(out var actor));

        var result = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            var itemResult = await items.LoadAsync(new WorkItemId(itemId), cancellationToken);
            if (!itemResult.IsSuccessGetValue(out var item))
                return itemResult.Error.ToFailureResult<Guid>();
            var context = new Cylon.Domain.MutationContext(
                new WorkActorId(executorId), DateTimeOffset.UtcNow);
            var startResult = item.StartExecution(actor, [], null, null, context);
            if (!startResult.IsSuccessGetValue(out var started))
                return startResult.Error.ToFailureResult<Guid>();
            var (_, execution, _) = started;
            var saved = await items.SaveAsync(item, cancellationToken);
            if (saved.IsFailure)
                return saved.Error.ToFailureResult<Guid>();
            var added = executions.Add(execution);
            return added.IsSuccess ? execution.Id.Value.ToResult() : added.Error.ToFailureResult<Guid>();
        });
        Assert.True(result.IsSuccessGetValue(out var executionId));
        return executionId;
    }

    private static async Task CompleteLegacyExecutionAsync(
        ApiFactory factory, Guid itemId, Guid executionId, Guid executorId)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var executions = services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        var actorResult = WorkActor.New(new WorkActorId(executorId), Cylon.Domain.WorkActors.WorkActorKind.Human,
            "Former executor", null, 1, true);
        Assert.True(actorResult.IsSuccessGetValue(out var actor));

        var result = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            var itemResult = await items.LoadAsync(new WorkItemId(itemId), cancellationToken);
            if (!itemResult.IsSuccessGetValue(out var item))
                return itemResult.Error.ToFailureResult<Unit>();
            var executionResult = await executions.LoadAsync(new WorkExecutionId(executionId), cancellationToken);
            if (!executionResult.IsSuccessGetValue(out var execution))
                return executionResult.Error.ToFailureResult<Unit>();
            var context = new Cylon.Domain.MutationContext(
                new WorkActorId(executorId), DateTimeOffset.UtcNow);
            var completed = item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded,
                "Historical execution passed.", context);
            if (!completed.IsSuccessGetValue(out _))
                return completed.Error.ToFailureResult<Unit>();
            var savedItem = await items.SaveAsync(item, cancellationToken);
            if (savedItem.IsFailure)
                return savedItem;
            return await executions.SaveAsync(execution, cancellationToken);
        });
        Assert.True(result.IsSuccessGetValue(out _));
    }

    private static async Task CompleteAsync(HttpClient client, Guid itemId, Guid executionId, string version)
    {
        using var request = Mutation(HttpMethod.Post,
            $"{Root}/{itemId}/executions/{executionId}/complete",
            """{"outcome":"succeeded","summary":"The child work passed."}""", version);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static HttpRequestMessage Mutation(
        HttpMethod method,
        string path,
        string body,
        string? ifMatch = null,
        bool includeVersion = true,
        bool includeAttribution = true)
    {
        var isOrdinaryWorkItemWrite = path == Root
            || path.StartsWith($"{Root}/", StringComparison.Ordinal)
                && !path.Contains("/executions", StringComparison.Ordinal)
                && !path.Contains("/reviews", StringComparison.Ordinal);
        var isExecutionWrite = path.EndsWith("/executions", StringComparison.Ordinal)
            || path.EndsWith("/complete", StringComparison.Ordinal);
        if (includeAttribution && (isOrdinaryWorkItemWrite || isExecutionWrite)
            && JsonNode.Parse(body) is JsonObject json
            && !json.ContainsKey("attribution"))
        {
            json["attribution"] = new JsonObject
            {
                ["kind"] = "human",
                ["label"] = "lifecycle test"
            };
            body = json.ToJsonString();
        }

        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", "http://localhost");
        if (includeVersion && ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ReadSingleReviewAsync(HttpClient client, Guid itemId)
    {
        using var response = await client.GetAsync($"{Root}/{itemId}/reviews");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return Assert.Single(json.RootElement.GetProperty("items").EnumerateArray()).Clone();
    }

    private static async Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(ApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync();
    }

    private static async Task<JsonElement> ReadSingleExecutionAsync(HttpClient client, Guid itemId)
    {
        using var response = await client.GetAsync($"{Root}/{itemId}/executions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return Assert.Single(json.RootElement.GetProperty("items").EnumerateArray()).Clone();
    }

    private static void AssertReviewClaims(
        JsonElement review,
        string expectedKind,
        string? expectedLabel = "shared label")
    {
        Assert.Equal(JsonValueKind.Null, review.GetProperty("reviewerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, review.GetProperty("isSelfReview").ValueKind);
        var attribution = review.GetProperty("reviewAttribution");
        Assert.Equal(expectedKind, attribution.GetProperty("kind").GetString());
        if (expectedLabel is null)
            Assert.Equal(JsonValueKind.Null, attribution.GetProperty("label").ValueKind);
        else
            Assert.Equal(expectedLabel, attribution.GetProperty("label").GetString());
        Assert.Equal("caller", attribution.GetProperty("source").GetString());
    }

    private static HttpRequestMessage AttributedMutation(
        HttpMethod method,
        string path,
        string body,
        string version,
        string kind,
        string? label)
    {
        var attribution = new JsonObject { ["kind"] = kind };
        if (label is not null)
            attribution["label"] = label;
        var attributedBody = AddJsonProperty(body, "attribution", attribution);
        return Mutation(method, path, attributedBody, version);
    }

    private static string AddJsonProperty(
        string body,
        string property,
        JsonNode? value,
        JsonObject? attribution = null)
    {
        var json = JsonNode.Parse(body)!.AsObject();
        json[property] = value?.DeepClone();
        if (attribution is not null)
            json["attribution"] = attribution;
        return json.ToJsonString();
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
    }

    private sealed class FailingAuditLog : IAuditLog
    {
        public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Error("Audit failure.").ToFailureResult<Unit>());

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }
}
