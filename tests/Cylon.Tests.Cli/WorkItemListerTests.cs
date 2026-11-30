using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Cli;

namespace Cylon.Tests.Cli;

public sealed class WorkItemListerTests
{
    [Fact]
    public async Task ListAsync_WithControlCharactersInTitle_EscapesTitleWithinOneRow()
    {
        var id = Guid.NewGuid();
        using var client = CreateClient(_ => JsonResponse(JsonSerializer.Serialize(new
        {
            page = 1,
            totalPages = 1,
            items = new[]
            {
                new
                {
                    id,
                    title = "Item\tcolumn\r\nrow\u001b[2J\u0007\b\u007f\u009b\u2028\u2029\\end",
                    status = "ready"
                }
            }
        })));

        var output = await WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null);

        var rows = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, rows.Length);
        var fields = rows[1].Split('\t');
        Assert.Equal(3, fields.Length);
        Assert.Equal(id.ToString(), fields[0]);
        Assert.Equal(
            "\"Item\\tcolumn\\r\\nrow\\u001B[2J\\u0007\\b\\u007F\\u009B\\u2028\\u2029\\\\end\"",
            fields[1]);
        Assert.Equal("ready", fields[2]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("backlog")]
    [InlineData("ready")]
    [InlineData("inProgress")]
    [InlineData("blocked")]
    [InlineData("awaitingReview")]
    [InlineData("rejected")]
    [InlineData("done")]
    [InlineData("cancelled")]
    public async Task ListAsync_WithMultiplePages_PrintsEveryItemAndForwardsFilter(string? status)
    {
        var requests = new List<string>();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        using var client = CreateClient(request =>
        {
            Assert.Empty(request.Headers);
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            var page = requests.Count;
            return JsonResponse(JsonSerializer.Serialize(new
            {
                page,
                totalPages = 2,
                items = new[]
                {
                    new { id = page == 1 ? firstId : secondId, title = $"Page {page}", status = status ?? "ready" }
                }
            }));
        });

        var output = await WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", status);

        var filter = status is null ? "" : $"&status={status}";
        Assert.Equal(new[]
        {
            $"/api/work-items?page=1&pageSize=25{filter}",
            $"/api/work-items?page=2&pageSize=25{filter}"
        }, requests);
        Assert.Contains(firstId.ToString(), output);
        Assert.Contains(secondId.ToString(), output);
        Assert.Contains("Page 1", output);
        Assert.Contains("Page 2", output);
        Assert.Contains(status ?? "ready", output);
    }

    [Fact]
    public async Task ListAsync_WithNoMatchingItems_ReportsEmptyResult()
    {
        using var client = CreateClient(_ => JsonResponse("""{"page":1,"totalPages":0,"items":[]}"""));

        var output = await WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null);

        Assert.Equal("No work items found." + Environment.NewLine, output);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ListAsync_WhenLaterPageFails_ReportsHttpStatusAndServerError(HttpStatusCode status)
    {
        var count = 0;
        using var client = CreateClient(_ => ++count == 1
            ? JsonResponse($$"""{"page":1,"totalPages":2,"items":[{"id":"{{Guid.NewGuid()}}","title":"First","status":"ready"}]}""")
            : new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"title":"Request failed","code":"test.failure","traceId":"test-trace"}""")
            });

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null));

        Assert.Contains(((int)status).ToString(), exception.Message);
        Assert.Contains("test.failure", exception.Message);
        Assert.Contains("test-trace", exception.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"page":2,"totalPages":2,"items":[]}""")]
    [InlineData("""{"page":1,"totalPages":-1,"items":[]}""")]
    [InlineData("""{"page":1,"totalPages":1,"items":null}""")]
    [InlineData("""{"page":1,"totalPages":1,"items":[null]}""")]
    [InlineData("""{"page":1,"totalPages":1,"items":[{"id":"invalid","title":"Item","status":"ready"}]}""")]
    public async Task ListAsync_WithInvalidResponse_ReportsFailure(string body)
    {
        using var client = CreateClient(_ => JsonResponse(body));

        await Assert.ThrowsAsync<JsonException>(
            () => WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListAsync_WhenTransportFails_DoesNotReturnSuccessfulOutput(bool timeout)
    {
        using var client = CreateClient(_ => timeout
            ? throw new TaskCanceledException("Request timed out.")
            : throw new HttpRequestException("Connection refused."));

        if (timeout)
            await Assert.ThrowsAsync<TaskCanceledException>(
                () => WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null));
        else
            await Assert.ThrowsAsync<HttpRequestException>(
                () => WorkItemLister.ListAsync(client, "http://127.0.0.1:12345", null));
    }

    private static HttpResponseMessage JsonResponse(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
