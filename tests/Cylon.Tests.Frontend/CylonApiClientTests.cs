using System.Net;
using System.Text;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Api;

namespace Cylon.Tests.Frontend;

public sealed class CylonApiClientTests
{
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
    }

    [Fact]
    public async Task SetPlanTitle_SendsBrowserClientAndCurrentConcurrencyValues()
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
        Assert.Equal("browser", captured.Headers["X-Cylon-Client"]);
        Assert.Equal("\"8\"", captured.Headers["If-Match"]);
        Assert.Contains("\"expectedRevision\":4", captured.Body, StringComparison.Ordinal);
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
