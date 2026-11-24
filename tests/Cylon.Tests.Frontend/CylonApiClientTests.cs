using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Frontend.Api;

namespace Cylon.Tests.Frontend;

public sealed class CylonApiClientTests
{
    [Fact]
    public async Task CreateWorkItem_SendsHumanAttributionAndReturnsCreatedId()
    {
        CapturedRequest? captured = null;
        using var http = CreateHttpClient(request =>
        {
            captured = Capture(request);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(
                    """{"id":"11111111-1111-4111-8111-111111111111"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });
        var client = new CylonApiClient(http);

        var id = await client.CreateWorkItemAsync("Build toolbar", "Add views", WorkItemKind.Implementation);

        Assert.Equal(Guid.Parse("11111111-1111-4111-8111-111111111111"), id);
        Assert.Equal(HttpMethod.Post, captured!.Method);
        Assert.Equal("/api/work-items", captured.Path);
        Assert.DoesNotContain("X-Cylon-Client", captured.Headers.Keys);
        using var body = JsonDocument.Parse(captured.Body);
        Assert.Equal("Build toolbar", body.RootElement.GetProperty("title").GetString());
        Assert.Equal("Add views", body.RootElement.GetProperty("description").GetString());
        Assert.Equal("implementation", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task ListWorkItems_UsesStringEnumsAndReturnsServerPaging()
    {
        CapturedRequest? captured = null;
        using var http = CreateHttpClient(request =>
        {
            captured = Capture(request);
            return JsonResponse("""
                {
                  "page":1,"pageSize":100,"totalCount":1,"unfilteredTotalCount":3,"totalPages":1,
                  "items":[{
                    "id":"11111111-1111-4111-8111-111111111111","parentId":null,"title":"Compile",
                    "planId":"22222222-2222-4222-8222-222222222222",
                    "description":"Build the frontend","version":2,"status":"inProgress","kind":"implementation",
                    "dependencies":[],"verificationCriteria":[],"createdAt":"2026-11-09T00:00:00Z",
                    "updatedAt":null,"currentExecutionId":null,"attemptCount":0
                  }]
                }
                """);
        });
        var client = new CylonApiClient(http);

        var page = await client.ListWorkItemsAsync(WorkItemStatus.InProgress, WorkItemKind.Implementation, 1);

        Assert.Equal("/api/work-items?page=1&pageSize=100&status=inProgress&kind=implementation", captured!.Path);
        Assert.Equal(3, page.UnfilteredTotalCount);
        Assert.Equal(WorkItemStatus.InProgress, Assert.Single(page.Items).Status);
        Assert.Equal(WorkItemKind.Implementation, page.Items[0].Kind);
        Assert.Equal(Guid.Parse("22222222-2222-4222-8222-222222222222"), page.Items[0].PlanId);
    }

    [Fact]
    public async Task SetPlanTitle_SendsCallerAttributionAndCurrentConcurrencyValues()
    {
        CapturedRequest? captured = null;
        using var http = CreateHttpClient(request =>
        {
            captured = Capture(request);
            return JsonResponse("""{"id":"11111111-1111-4111-8111-111111111111"}""");
        });
        var client = new CylonApiClient(http);
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");

        await client.SetPlanTitleAsync(planId, "Updated title", 4, "\"8\"");

        Assert.Equal(HttpMethod.Put, captured!.Method);
        Assert.Equal("/api/plans/11111111-1111-4111-8111-111111111111/title", captured.Path);
        Assert.DoesNotContain("X-Cylon-Client", captured.Headers.Keys);
        Assert.Equal("\"8\"", captured.Headers["If-Match"]);
        using var body = JsonDocument.Parse(captured.Body);
        Assert.Equal(4, body.RootElement.GetProperty("expectedRevision").GetInt32());
        Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
        Assert.False(body.RootElement.GetProperty("attribution").TryGetProperty("source", out _));
    }

    [Fact]
    public async Task PlanTerminalMutations_SendCallerAttributionAndCurrentConcurrencyValues()
    {
        var requests = new List<CapturedRequest>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(Capture(request));
            return JsonResponse("""{"id":"11111111-1111-4111-8111-111111111111"}""");
        });
        var client = new CylonApiClient(http);
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");

        await client.ClosePlanAsync(planId, 4, "\"8\"");
        await client.AbandonPlanAsync(planId, 4, "\"8\"");

        Assert.Equal([HttpMethod.Post, HttpMethod.Post], requests.Select(request => request.Method));
        Assert.Equal(
            [
                "/api/plans/11111111-1111-4111-8111-111111111111/close",
                "/api/plans/11111111-1111-4111-8111-111111111111/abandon"
            ],
            requests.Select(request => request.Path));
        Assert.All(requests, request =>
        {
            Assert.DoesNotContain("X-Cylon-Client", request.Headers.Keys);
            Assert.Equal("\"8\"", request.Headers["If-Match"]);
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal(4, body.RootElement.GetProperty("expectedRevision").GetInt32());
            Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
        });
    }

    [Fact]
    public async Task ListAllWorkItems_FetchesEveryApiPage()
    {
        var requests = new List<string>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            var itemId = requests.Count == 1
                ? "11111111-1111-4111-8111-111111111111"
                : "22222222-2222-4222-8222-222222222222";
            return JsonResponse($$"""
                {
                  "page":{{requests.Count}},"pageSize":100,"totalCount":2,"unfilteredTotalCount":2,"totalPages":2,
                  "items":[{
                    "id":"{{itemId}}","parentId":null,"title":"Item {{requests.Count}}","description":"",
                    "version":1,"status":"backlog","kind":"general","dependencies":[],
                    "verificationCriteria":[],"createdAt":"2026-11-09T00:00:00Z",
                    "updatedAt":null,"currentExecutionId":null,"attemptCount":0
                  }]
                }
                """);
        });
        var client = new CylonApiClient(http);

        var result = await client.ListAllWorkItemsAsync(null, null);

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(
            ["/api/work-items?page=1&pageSize=100", "/api/work-items?page=2&pageSize=100"],
            requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListAllWorkItems_RetriesOverlapOnce(bool remainsOverlapped)
    {
        var requests = 0;
        using var http = CreateHttpClient(request =>
        {
            requests++;
            var secondPage = request.RequestUri!.Query.Contains("page=2&", StringComparison.Ordinal);
            var itemId = secondPage && requests > 2 && !remainsOverlapped
                ? "22222222-2222-4222-8222-222222222222"
                : "11111111-1111-4111-8111-111111111111";
            return JsonResponse($$"""
                {"page":1,"pageSize":100,"totalCount":2,"totalPages":2,
                 "items":[{"id":"{{itemId}}","title":"Item","description":"","version":1,
                 "status":"backlog","kind":"general","dependencies":[],"verificationCriteria":[],
                 "createdAt":"2026-11-09T00:00:00Z","attemptCount":0}]}
                """);
        });
        var client = new CylonApiClient(http);
        if (remainsOverlapped)
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.ListAllWorkItemsAsync(null, null));
        else
            Assert.Equal(2, (await client.ListAllWorkItemsAsync(null, null)).Items.Count);
        Assert.Equal(4, requests);
    }

    [Fact]
    public async Task ListPlans_UsesSelectedStatusAndExplicitPage()
    {
        CapturedRequest? captured = null;
        using var http = CreateHttpClient(request =>
        {
            captured = Capture(request);
            return JsonResponse("""
                {
                  "page":2,"pageSize":25,"totalCount":26,"totalPages":2,
                  "items":[{
                    "id":"11111111-1111-4111-8111-111111111111","title":"Plan","body":"",
                    "checklist":[],"status":"agreed","version":8,"revision":4,
                    "agreedRevision":4,"agreedBy":null,"agreedAt":null,
                    "createdAt":"2026-11-09T00:00:00Z","updatedAt":null
                  }]
                }
                """);
        });
        var client = new CylonApiClient(http);

        var page = await client.ListPlansAsync(PlanStatus.Agreed, 2);

        Assert.Equal("/api/plans?page=2&pageSize=25&status=agreed", captured!.Path);
        Assert.Equal(2, page.Page);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal(PlanStatus.Agreed, Assert.Single(page.Items).Status);
    }

    [Fact]
    public async Task ListAllPlans_FetchesEveryPageWithoutStatusFilters()
    {
        var requests = new List<string>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            var id = requests.Count == 1
                ? "11111111-1111-4111-8111-111111111111"
                : "22222222-2222-4222-8222-222222222222";
            return JsonResponse($$"""
                {
                  "page":{{requests.Count}},"pageSize":100,"totalCount":101,"totalPages":2,
                  "items":[{
                    "id":"{{id}}","title":"Plan {{requests.Count}}","body":"","checklist":[],
                    "status":"draft","version":1,"revision":1,"agreedRevision":null,
                    "agreedBy":null,"agreedAt":null,"createdAt":"2026-11-09T00:00:00Z","updatedAt":null
                  }]
                }
                """);
        });
        var client = new CylonApiClient(http);

        var result = await client.ListAllPlansAsync();

        Assert.Equal(101, result.TotalCount);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(
            ["/api/plans?page=1&pageSize=100", "/api/plans?page=2&pageSize=100"],
            requests);
    }

    [Fact]
    public async Task ChecklistMutations_SendExpectedRevisionAndQuotedEtag()
    {
        var requests = new List<CapturedRequest>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(Capture(request));
            return JsonResponse("""{"id":"11111111-1111-4111-8111-111111111111"}""");
        });
        var client = new CylonApiClient(http);
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var itemId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var actions = new Func<Task>[]
        {
            () => client.SetPlanBodyAsync(planId, "Body", 4, "\"8\""),
            () => client.AddPlanChecklistItemAsync(planId, "New item", 4, "\"8\""),
            () => client.EditPlanChecklistItemAsync(planId, itemId, "Edited item", 4, "\"8\""),
            () => client.RemovePlanChecklistItemAsync(planId, itemId, 4, "\"8\""),
            () => client.ReorderPlanChecklistAsync(planId, [itemId], 4, "\"8\""),
            () => client.SetPlanChecklistItemCheckedAsync(planId, itemId, true, 4, "\"8\"")
        };

        foreach (var action in actions)
            await action();

        Assert.Equal(6, requests.Count);
        Assert.All(requests, request =>
        {
            Assert.DoesNotContain("X-Cylon-Client", request.Headers.Keys);
            Assert.Equal("\"8\"", request.Headers["If-Match"]);
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal(4, body.RootElement.GetProperty("expectedRevision").GetInt32());
            Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
        });
        Assert.Equal(
            [
                "/api/plans/11111111-1111-4111-8111-111111111111/body",
                "/api/plans/11111111-1111-4111-8111-111111111111/checklist",
                "/api/plans/11111111-1111-4111-8111-111111111111/checklist/22222222-2222-4222-8222-222222222222",
                "/api/plans/11111111-1111-4111-8111-111111111111/checklist/22222222-2222-4222-8222-222222222222",
                "/api/plans/11111111-1111-4111-8111-111111111111/checklist/order",
                "/api/plans/11111111-1111-4111-8111-111111111111/checklist/22222222-2222-4222-8222-222222222222/checked"
            ],
            requests.Select(request => request.Path));
    }

    [Fact]
    public async Task FailedMutation_ThrowsAnApiExceptionWithProblemDetails()
    {
        using var http = CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
        {
            Content = new StringContent(
                """{"title":"The request failed.","detail":"Reload the plan.","code":"stale_version","traceId":"trace-1"}""",
                Encoding.UTF8,
                "application/problem+json")
        });
        var client = new CylonApiClient(http);

        var error = await Assert.ThrowsAsync<CylonApiException>(() =>
            client.SetPlanTitleAsync(Guid.NewGuid(), "Updated title", 4, "\"8\""));

        Assert.Equal(HttpStatusCode.PreconditionFailed, error.StatusCode);
        Assert.Equal("stale_version", error.Code);
        Assert.Equal("trace-1", error.TraceId);
        Assert.Equal("Reload the plan.", error.Detail);
    }

    [Fact]
    public async Task HistoryReads_DeserializeActionAttribution()
    {
        using var http = CreateHttpClient(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/plans/11111111-1111-4111-8111-111111111111" => VersionedJsonResponse("""
                {
                  "id":"11111111-1111-4111-8111-111111111111","title":"Plan","body":"",
                  "checklist":[],"status":"draft","version":1,"revision":1,"agreedRevision":1,
                  "agreedBy":null,"agreedAt":null,"createdAt":"2026-11-09T00:00:00Z",
                  "updatedAt":null,
                  "agreementAttribution":{"kind":"human","label":"decision caller","source":"caller"}
                }
                """, "\"1\""),
            "/api/work-items/11111111-1111-4111-8111-111111111111/executions" => JsonResponse("""
                {"items":[{
                  "id":"22222222-2222-4222-8222-222222222222",
                  "workItemId":"11111111-1111-4111-8111-111111111111",
                  "executorId":"33333333-3333-4333-8333-333333333333","executorKind":"human",
                  "attemptNumber":1,"provider":null,"model":null,"version":1,
                  "startedAt":"2026-11-09T00:00:00Z","completedAt":null,
                  "outcome":null,"summary":null,
                  "startAttribution":{"kind":"human","label":"starter","source":"caller"},
                  "completionAttribution":null
                }]}
                """),
            "/api/work-items/11111111-1111-4111-8111-111111111111/reviews" => JsonResponse("""
                {"items":[{
                  "id":"44444444-4444-4444-8444-444444444444",
                  "workItemId":"11111111-1111-4111-8111-111111111111",
                  "executionId":"22222222-2222-4222-8222-222222222222",
                  "executorId":"33333333-3333-4333-8333-333333333333",
                  "reviewerId":"55555555-5555-4555-8555-555555555555",
                  "isSelfReview":false,"executionOutcome":"succeeded","verdict":"approved",
                  "criterionResults":[],"cause":null,"recommendation":null,
                  "recoveryDecision":null,"recoveryReason":null,"version":1,
                  "reviewedAt":"2026-11-09T00:00:00Z","recoveryChildIds":[],
                  "reviewAttribution":{"kind":"agent","label":"reviewer","source":"caller"}
                }]}
                """),
            _ => throw new InvalidOperationException("Unexpected API path.")
        });
        var client = new CylonApiClient(http);

        var plan = await client.GetPlanAsync(Guid.Parse("11111111-1111-4111-8111-111111111111"));
        var executions = await client.GetWorkExecutionsAsync(Guid.Parse("11111111-1111-4111-8111-111111111111"));
        var reviews = await client.GetWorkReviewsAsync(Guid.Parse("11111111-1111-4111-8111-111111111111"));

        AssertAttribution(plan.Value.AgreementAttribution, "human", "decision caller");
        var execution = Assert.Single(executions.Items);
        AssertAttribution(execution.StartAttribution, "human", "starter");
        Assert.Null(execution.CompletionAttribution);
        AssertAttribution(Assert.Single(reviews.Items).ReviewAttribution, "agent", "reviewer");
    }

    private static void AssertAttribution(CallerAttribution? attribution, string kind, string label)
    {
        Assert.NotNull(attribution);
        Assert.Equal(kind, JsonNamingPolicy.CamelCase.ConvertName(attribution.Kind.ToString()));
        Assert.Equal(label, attribution.Label);
        Assert.Equal(AttributionSource.Caller, attribution.Source);
    }

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(new StubHandler(handler)) { BaseAddress = new Uri("http://localhost/") };

    private static CapturedRequest Capture(HttpRequestMessage request) =>
        new(
            request.Method,
            request.RequestUri!.PathAndQuery,
            request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value),
                StringComparer.OrdinalIgnoreCase),
            request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "");

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage VersionedJsonResponse(string json, string etag)
    {
        var response = JsonResponse(json);
        response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag);
        return response;
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string Path,
        IReadOnlyDictionary<string, string> Headers,
        string Body);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
