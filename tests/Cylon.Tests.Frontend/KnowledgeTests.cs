using System.Net;
using System.Reflection;
using System.Text;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Cylon.Application.Contracts.Knowledge;

namespace Cylon.Tests.Frontend;

public sealed class KnowledgeTests
{
    [Fact]
    public async Task List_EncodesContinuationToken()
    {
        using var http = Client(request =>
        {
            Assert.Equal("/api/knowledge/documents?pageSize=25&continuationToken=a%2Bb%2F%3D", request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json("""{"items":[],"snapshot":1,"continuationToken":null}"""));
        });
        var result = await new CylonApiClient(http).ListKnowledgeAsync("a+b/=");
        Assert.Empty(result.Items);
        Assert.Null(result.ContinuationToken);
    }

    [Fact]
    public async Task Detail_EncodesReferenceAndContinuationToken()
    {
        using var http = Client(request =>
        {
            Assert.Equal("/api/knowledge/documents/by-reference?reference=a%2Fb%20%26c&continuationToken=next%2B", request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json("""{"reference":"a/b &c","markdown":"# Safe text","revision":2,"isComplete":true}"""));
        });
        var result = await new CylonApiClient(http).GetKnowledgeAsync("a/b &c", "next+");
        Assert.Equal("# Safe text", result.Markdown);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public async Task List_TimeoutClearsLoadingAndRetryCanLoadEmptyPage()
    {
        var calls = 0;
        using var http = Client(_ => ++calls == 1
            ? Task.FromException<HttpResponseMessage>(new TaskCanceledException())
            : Task.FromResult(Json("""{"items":[],"snapshot":1,"continuationToken":null}""")));
        var page = new Knowledge();
        typeof(Knowledge).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, new CylonApiClient(http));
        await Invoke(page, "LoadAsync");
        Assert.Contains("retry", Field<string>(page, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<bool>(page, "_loading"));
        await Invoke(page, "LoadAsync");
        Assert.Null(Field<string?>(page, "_error"));
        Assert.False(Field<bool>(page, "_loading"));
    }

    [Fact]
    public async Task List_StaleFailureCannotOverwriteCurrentPage()
    {
        var stale = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        using var http = Client(_ => ++calls == 1 ? stale.Task
            : Task.FromResult(Json("""{"items":[],"snapshot":2,"continuationToken":"next"}""")));
        var page = Page(http);
        var first = Invoke(page, "LoadAsync");
        await Invoke(page, "LoadAsync");
        stale.SetException(new HttpRequestException());
        await first;
        Assert.Null(Field<string?>(page, "_error"));
        Assert.Equal(2, Field<KnowledgeDocumentPage>(page, "_page").Snapshot);
        Assert.False(Field<bool>(page, "_loading"));
    }

    [Fact]
    public async Task List_NextAndPreviousUseSavedTokens()
    {
        var paths = new List<string>();
        using var http = Client(request =>
        {
            paths.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json("""{"items":[],"snapshot":2,"continuationToken":"next"}"""));
        });
        var page = Page(http);
        await Invoke(page, "LoadAsync");
        await Invoke(page, "NextAsync");
        await Invoke(page, "PreviousAsync");
        Assert.Equal(paths[0], paths[2]);
        Assert.EndsWith("continuationToken=next", paths[1]);
    }

    [Fact]
    public async Task Detail_FailedContinuationPreservesContentAndRetryAppendsOnce()
    {
        var calls = 0;
        using var http = Client(_ => ++calls switch
        {
            1 => Task.FromResult(Json("""{"reference":"a","markdown":"First","revision":2,"isComplete":false,"continuationToken":"more"}""")),
            2 => Task.FromException<HttpResponseMessage>(new TaskCanceledException()),
            _ => Task.FromResult(Json("""{"reference":"a","markdown":"Last","revision":2,"isComplete":true}"""))
        });
        var page = Page(http);
        await Invoke(page, "SelectAsync", "a");
        await Invoke(page, "MoreAsync");
        Assert.Equal("First", Field<string>(page, "_markdown"));
        Assert.NotNull(Field<string?>(page, "_error"));
        await Invoke(page, "LoadAsync");
        Assert.Equal("First\nLast", Field<string>(page, "_markdown"));
        Assert.True(Field<KnowledgeDocumentReadModel>(page, "_detail").IsComplete);
    }

    [Fact]
    public async Task Detail_BackInvalidatesPendingSelection()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        using var http = Client(request => request.RequestUri!.AbsolutePath.EndsWith("by-reference")
            ? pending.Task : Task.FromResult(Json("""{"items":[],"snapshot":2}""")));
        var page = Page(http);
        var selection = Invoke(page, "SelectAsync", "a");
        await Invoke(page, "BackAsync");
        pending.SetResult(Json("""{"reference":"a","markdown":"Stale","revision":2}"""));
        await selection;
        Assert.Null(Field<KnowledgeDocumentReadModel?>(page, "_detail"));
        Assert.Null(Field<string?>(page, "_reference"));
        Assert.False(Field<bool>(page, "_loading"));
    }

    private static Knowledge Page(HttpClient http)
    {
        var page = new Knowledge();
        typeof(Knowledge).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, new CylonApiClient(http));
        return page;
    }
    private static Task Invoke(object page, string method, params object[] arguments) => (Task)page.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, arguments)!;
    private static T Field<T>(object page, string field) => (T)page.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) => new(new Handler(send)) { BaseAddress = new("http://localhost/") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
