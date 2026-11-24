using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Frontend.Api;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemLifecycleClientTests
{
    [Fact]
    public async Task LifecycleMutations_SendHumanAttributionVersionAndTypedPayloads()
    {
        var item = Guid.NewGuid();
        var execution = Guid.NewGuid();
        var criterion = Guid.NewGuid();
        var requests = new List<(string Path, string Body)>();
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.False(request.Headers.Contains("X-Cylon-Client"));
            Assert.False(request.Headers.Contains("Origin"));
            Assert.Equal("\"7\"", request.Headers.IfMatch.Single().ToString());
            var body = await request.Content!.ReadAsStringAsync();
            using var json = JsonDocument.Parse(body);
            Assert.Equal("human", json.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
            Assert.False(json.RootElement.GetProperty("attribution").TryGetProperty("source", out _));
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions", StringComparison.Ordinal))
            {
                Assert.False(json.RootElement.TryGetProperty("provider", out _));
                Assert.False(json.RootElement.TryGetProperty("model", out _));
            }
            requests.Add((request.RequestUri!.AbsolutePath, body));
            return Json("""{"id":"11111111-1111-4111-8111-111111111111"}""");
        })) { BaseAddress = new Uri("http://localhost/") };
        var client = new CylonApiClient(http);

        await client.MarkWorkItemReadyAsync(item, "\"7\"");
        await client.StartWorkExecutionAsync(item, "\"7\"");
        await client.CompleteWorkExecutionAsync(item, execution, WorkExecutionOutcome.Abandoned, "Stopped", "\"7\"");
        await client.ReviewSuccessfulExecutionAsync(item, execution, [new(criterion, false)], "\"7\"");
        await client.ReviewFailedExecutionAsync(item, execution, WorkRecoveryDecision.Unresolved, "Cause", "Fix", "Wait", "\"7\"");
        await client.ReviewFailedExecutionAndDecomposeAsync(item, execution, "Cause", "Fix", "Split", true,
            [new(Guid.NewGuid(), item, "Child", "Resolve the failure", WorkItemKind.Implementation, [], [])], "\"7\"");
        await client.UnblockWorkItemAsync(item, "\"7\"");
        await client.CancelWorkItemAsync(item, "Stopped", "\"7\"");
        await client.RecoverWorkExecutionModelMismatchAsync(item, execution, ModelMismatchRecoveryDecision.Retry, "\"7\"");
        await client.RecoverWorkExecutionModelMismatchAsync(item, execution, ModelMismatchRecoveryDecision.Review, "\"7\"");

        Assert.Equal(new[]
        {
            $"/api/work-items/{item}/ready",
            $"/api/work-items/{item}/executions",
            $"/api/work-items/{item}/executions/{execution}/complete",
            $"/api/work-items/{item}/executions/{execution}/review/success",
            $"/api/work-items/{item}/executions/{execution}/review/failure",
            $"/api/work-items/{item}/executions/{execution}/review/decompose",
            $"/api/work-items/{item}/unblock",
            $"/api/work-items/{item}/cancel",
            $"/api/work-items/{item}/executions/{execution}/model-mismatch/recover",
            $"/api/work-items/{item}/executions/{execution}/model-mismatch/recover"
        }, requests.Select(request => request.Path));
        using var completion = JsonDocument.Parse(requests[2].Body);
        Assert.Equal("abandoned", completion.RootElement.GetProperty("outcome").GetString());
        using var review = JsonDocument.Parse(requests[3].Body);
        Assert.False(review.RootElement.GetProperty("criterionResults")[0].GetProperty("passed").GetBoolean());
        using var recovery = JsonDocument.Parse(requests[5].Body);
        Assert.True(recovery.RootElement.GetProperty("resolutionIsClear").GetBoolean());
        Assert.Equal(item, recovery.RootElement.GetProperty("children")[0].GetProperty("parentId").GetGuid());
        using var retry = JsonDocument.Parse(requests[8].Body);
        Assert.Equal("retry", retry.RootElement.GetProperty("decision").GetString());
        using var restoreReview = JsonDocument.Parse(requests[9].Body);
        Assert.Equal("review", restoreReview.RootElement.GetProperty("decision").GetString());
    }

    [Fact]
    public async Task Histories_ReadTypedItemsWithoutMutationHeaders()
    {
        var paths = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.False(request.Headers.Contains("X-Cylon-Client"));
            paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json("""{"items":[]}"""));
        })) { BaseAddress = new Uri("http://localhost/") };
        var client = new CylonApiClient(http);
        var id = Guid.NewGuid();

        Assert.Empty((await client.GetWorkExecutionsAsync(id)).Items);
        Assert.Empty((await client.GetWorkReviewsAsync(id)).Items);
        Assert.Equal(new[] { $"/api/work-items/{id}/executions", $"/api/work-items/{id}/reviews" }, paths);
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request);
    }
}
