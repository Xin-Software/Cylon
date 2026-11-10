using System.Net;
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

    [Fact]
    public async Task RecoveryDecomposition_PersistsChildrenAndGatesRetryUntilTheyAreDone()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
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
            "title":"Correction","description":"Fix the cause","kind":"implementation","dependencies":[],"verificationCriteria":[]}],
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
        await AssertStatusAsync(client, childId, "backlog");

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
            "title":"Recovery child","description":"Complete the recovery","kind":"general","dependencies":[],"verificationCriteria":[]}]}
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
    public async Task SuccessfulReview_WaitsForEveryChildBranchToClose()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client, "Parent");
        var childReferenceId = Guid.NewGuid();

        using var decompose = Mutation(HttpMethod.Post, $"{Root}/{parentId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{childReferenceId}}","parentId":"{{parentId}}",
            "title":"Child","description":"An open child","kind":"general","dependencies":[],"verificationCriteria":[]}]}
            """, "\"1\"");
        using var decomposeResponse = await client.SendAsync(decompose);
        Assert.Equal(HttpStatusCode.OK, decomposeResponse.StatusCode);
        using var childrenJson = await JsonDocument.ParseAsync(await decomposeResponse.Content.ReadAsStreamAsync());
        var childId = childrenJson.RootElement.GetProperty("ids")[0].GetGuid();

        await MarkReadyAsync(client, parentId, "\"2\"");
        var parentExecutionId = await StartAsync(client, parentId, "\"3\"");
        await CompleteAsync(client, parentId, parentExecutionId, "\"4\"");
        using var prematureReview = Mutation(HttpMethod.Post,
            $"{Root}/{parentId}/executions/{parentExecutionId}/review/success",
            """{"criterionResults":[],"attribution":{"kind":"human","label":"parent reviewer"}}""", "\"5\"");
        using var prematureResponse = await client.SendAsync(prematureReview);
        await AssertProblemAsync(prematureResponse, HttpStatusCode.BadRequest, "invalid_request");
        await AssertStatusAsync(client, parentId, "awaitingReview");
        using var emptyReviews = await client.GetAsync($"{Root}/{parentId}/reviews");
        using var emptyReviewsJson = await JsonDocument.ParseAsync(await emptyReviews.Content.ReadAsStreamAsync());
        Assert.Empty(emptyReviewsJson.RootElement.GetProperty("items").EnumerateArray());

        await MarkReadyAsync(client, childId, "\"1\"");
        var childExecutionId = await StartAsync(client, childId, "\"2\"");
        await CompleteAsync(client, childId, childExecutionId, "\"3\"");
        using var childReview = Mutation(HttpMethod.Post,
            $"{Root}/{childId}/executions/{childExecutionId}/review/success",
            """{"criterionResults":[],"attribution":{"kind":"agent","label":"child reviewer"}}""", "\"4\"");
        using var childReviewResponse = await client.SendAsync(childReview);
        Assert.Equal(HttpStatusCode.OK, childReviewResponse.StatusCode);

        using var parentReview = Mutation(HttpMethod.Post,
            $"{Root}/{parentId}/executions/{parentExecutionId}/review/success",
            """{"criterionResults":[],"attribution":{"kind":"agent","label":"parent reviewer"}}""", "\"5\"");
        using var parentReviewResponse = await client.SendAsync(parentReview);
        Assert.Equal(HttpStatusCode.OK, parentReviewResponse.StatusCode);
        await AssertStatusAsync(client, parentId, "done");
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

    private static async Task<Guid> CreateItemAsync(HttpClient client, string title = "Lifecycle item")
    {
        using var response = await client.SendAsync(Mutation(HttpMethod.Post, Root,
            $$"""{"title":"{{title}}","description":"Lifecycle test","kind":"general"}""", includeVersion: false));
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
