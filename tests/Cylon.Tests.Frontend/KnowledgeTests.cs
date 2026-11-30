using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Cylon.Application.Contracts.Knowledge;

namespace Cylon.Tests.Frontend;

public sealed class KnowledgeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completed_save_marks_reselected_document_stale_without_losing_draft(bool editing)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = Client(async request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                started.SetResult();
                await release.Task;
                return Json("{}");
            }
            if (request.Method == HttpMethod.Post)
                return Json("""{"items":[],"snapshot":1,"isComplete":true,"continuationToken":null}""");
            var reference = request.RequestUri!.Query.Contains("second") ? "second" : "first";
            return Json($$"""{"id":"44444444-4444-4444-4444-444444444444","reference":"{{reference}}","kind":"concept","markdown":"old","title":"Title","description":"Description","tags":[],"sources":[],"type":"Type","lifecycle":"stable","revision":1,"contentHash":"hash","createdAt":"2026-11-27T12:00:00Z","isComplete":true,"firstLine":1,"lastLine":1,"indexingState":"indexed"}""");
        });
        var page = Page(http);
        await Invoke(page, "SelectAsync", "first");
        SetField(page, "_editMarkdown", "saved content");
        var pending = Invoke(page, "SaveAsync");
        await started.Task;
        await Invoke(page, "SelectAsync", "second");
        await Invoke(page, "SelectAsync", "first");
        if (editing)
        {
            SetField(page, "_editing", true);
            SetField(page, "_editMarkdown", "new draft");
        }
        release.SetResult();
        await pending;
        Assert.Equal("first", Field<string>(page, "_reference"));
        Assert.True(Field<bool>(page, "_documentStale"));
        if (editing)
        {
            Assert.True(Field<bool>(page, "_editing"));
            Assert.Equal("new draft", Field<string>(page, "_editMarkdown"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delayed_load_cannot_replace_newer_document(bool delayRelationships)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = false;
        using var http = Client(async request =>
        {
            if (!delayed && (delayRelationships ? request.Method == HttpMethod.Post : request.RequestUri!.Query.Contains("first")))
            {
                delayed = true;
                started.SetResult();
                await release.Task;
                if (delayRelationships) throw new HttpRequestException();
                return Json("""{"reference":"first","markdown":"Stale","title":"First","tags":[],"sources":[],"revision":1,"isComplete":true}""");
            }
            if (request.Method == HttpMethod.Post)
                return Json("""{"items":[],"snapshot":1,"isComplete":true,"continuationToken":null}""");
            return Json("""{"reference":"second","markdown":"Current","title":"Second","tags":[],"sources":[],"revision":1,"isComplete":true}""");
        });
        var page = Page(http);
        var first = Invoke(page, "SelectAsync", "first");
        await started.Task;
        await Invoke(page, "SelectAsync", "second");
        release.SetResult();
        await first;
        Assert.Equal("second", Field<string>(page, "_reference"));
        Assert.Equal("Current", Field<string>(page, "_markdown"));
        Assert.Null(Field<string?>(page, "_relationshipError"));
    }

    [Theory]
    [InlineData("different")]
    [InlineData("same")]
    [InlineData("catalog")]
    public async Task Delayed_save_does_not_replace_a_newer_selection(string destination)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new List<string>();
        using var http = Client(async request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                started.SetResult();
                await release.Task;
                return Json("{}");
            }
            if (request.Method == HttpMethod.Post)
                return Json("""{"items":[],"snapshot":1,"isComplete":true,"continuationToken":null}""");
            if (request.RequestUri!.AbsolutePath.EndsWith("by-reference"))
            {
                var reference = request.RequestUri.Query.Contains("second") ? "second" : "first";
                requested.Add(reference);
                return Json($$"""{"id":"44444444-4444-4444-4444-444444444444","reference":"{{reference}}","kind":"concept","markdown":"content","title":"Title","description":"Description","tags":[],"sources":[],"type":"Type","lifecycle":"stable","revision":1,"contentHash":"hash","createdAt":"2026-11-27T12:00:00Z","isComplete":true,"firstLine":1,"lastLine":1,"indexingState":"indexed"}""");
            }
            return Json("""{"items":[],"snapshot":1,"continuationToken":null}""");
        });
        var page = Page(http);
        await Invoke(page, "SelectAsync", "first");
        SetField(page, "_editMarkdown", "updated");
        var pending = Invoke(page, "SaveAsync");
        await started.Task;
        if (destination == "catalog") await Invoke(page, "BackAsync");
        else await Invoke(page, "SelectAsync", destination == "same" ? "first" : "second");
        var count = requested.Count;
        release.SetResult();
        await pending;
        Assert.Equal(destination == "catalog" ? null : destination == "same" ? "first" : "second", Field<string?>(page, "_reference"));
        Assert.Equal(count, requested.Count);
    }

    [Theory]
    [InlineData("pagination", false)]
    [InlineData("pagination", true)]
    [InlineData("relationships", false)]
    [InlineData("relationships", true)]
    [InlineData("save", false)]
    [InlineData("save", true)]
    public async Task Pending_knowledge_operations_keep_their_original_context(string operation, bool switchProject)
    {
        var project = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contexts = new List<(string Project, string Workspace)>();
        using var http = new HttpClient(new DirectHandler(async request =>
        {
            contexts.Add((request.Headers.GetValues("X-Cylon-Project").Single(), request.Headers.GetValues("X-Cylon-Workspace").Single()));
            if (contexts.Count == 1) { started.SetResult(); await release.Task; }
            if (request.Method == HttpMethod.Put) return Json("{}");
            if (request.Method == HttpMethod.Post) return Json("""{"items":[],"snapshot":1,"isComplete":true,"continuationToken":null}""");
            if (request.RequestUri!.AbsolutePath.EndsWith("by-reference"))
                return Json("""{"id":"44444444-4444-4444-4444-444444444444","reference":"test","kind":"concept","markdown":"content","title":"Title","description":"Description","tags":[],"sources":[],"type":"Type","lifecycle":"stable","revision":1,"contentHash":"hash","createdAt":"2026-11-27T12:00:00Z","isComplete":true,"firstLine":1,"lastLine":1,"indexingState":"indexed"}""");
            return Json(contexts.Count == 1 && operation == "pagination"
                ? """{"items":[],"snapshot":1,"continuationToken":"next"}"""
                : """{"items":[],"snapshot":1,"continuationToken":null}""");
        })) { BaseAddress = new("http://localhost/") };
        var api = new CylonApiClient(http) { ProjectId = project, WorkspaceId = workspace };
        var page = new Knowledge();
        typeof(Knowledge).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, api);
        if (operation == "pagination") SetField(page, "_referenceFilter", "test");
        if (operation == "save")
        {
            SetField(page, "_detail", new KnowledgeDocumentReadModel(Guid.NewGuid(), "test", KnowledgeDocumentType.Concept,
                "old", "Title", "Description", [], [], "Type", KnowledgeLifecycle.Stable, 1, "hash", DateTimeOffset.UtcNow, null, true, 1, 1, null, "indexed"));
            SetField(page, "_editMarkdown", "new");
        }
        var pending = operation switch
        {
            "pagination" => Invoke(page, "LoadCatalogIndexAsync"),
            "relationships" => Invoke(page, "SelectAsync", "test"),
            _ => Invoke(page, "SaveAsync")
        };
        await started.Task;
        if (switchProject) api.ProjectId = Guid.NewGuid();
        api.WorkspaceId = Guid.NewGuid();
        release.SetResult();
        await pending;
        Assert.True(contexts.Count >= 2);
        Assert.All(contexts, context => Assert.Equal((project.ToString(), workspace.ToString()), context));
    }

    private static void SetField(object page, string field, object value) =>
        page.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, value);

    [Fact]
    public async Task Edit_sends_selected_workspace_and_document_revision()
    {
        var project = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var id = Guid.NewGuid();
        using var http = new HttpClient(new DirectHandler(async request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal($"/api/knowledge/concepts/{id}", request.RequestUri!.AbsolutePath);
            Assert.Equal(workspace.ToString(), request.Headers.GetValues("X-Cylon-Workspace").Single());
            Assert.Equal("\"3\"", request.Headers.GetValues("If-Match").Single());
            using var body = await JsonDocument.ParseAsync(await request.Content!.ReadAsStreamAsync());
            Assert.Equal("Updated content", body.RootElement.GetProperty("markdown").GetString());
            Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
            return Json("{}");
        })) { BaseAddress = new("http://localhost/") };
        var api = new CylonApiClient(http) { ProjectId = project, WorkspaceId = workspace };
        var document = new KnowledgeDocumentReadModel(id, "test", KnowledgeDocumentType.Concept, "old", "Title", "Description", [], [], "Type", KnowledgeLifecycle.Stable, 3, "hash", DateTimeOffset.UtcNow, null, true, 1, 1, null, "indexed");
        await api.UpdateKnowledgeAsync(document, "Updated content");
    }

    [Fact]
    public async Task Selected_workspace_is_sent_with_project_and_cleared_on_project_change()
    {
        var project = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        using var http = new HttpClient(new DirectHandler(request =>
        {
            Assert.Equal(project.ToString(), request.Headers.GetValues("X-Cylon-Project").Single());
            Assert.Equal(workspace.ToString(), request.Headers.GetValues("X-Cylon-Workspace").Single());
            return Task.FromResult(Json("""{"items":[],"snapshot":1,"continuationToken":null}"""));
        })) { BaseAddress = new("http://localhost/") };
        var api = new CylonApiClient(http) { ProjectId = project, WorkspaceId = workspace };
        await api.ListKnowledgeAsync();
        api.ProjectId = Guid.NewGuid();
        Assert.Null(api.WorkspaceId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.ListKnowledgeAsync());
    }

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
    public async Task Relationships_UsesBidirectionalQueryAndContinuationToken()
    {
        using var http = Client(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/knowledge/relationships/query", request.RequestUri!.AbsolutePath);
            using var body = await JsonDocument.ParseAsync(await request.Content!.ReadAsStreamAsync());
            Assert.Equal("a", body.RootElement.GetProperty("reference").GetString());
            Assert.Equal("both", body.RootElement.GetProperty("direction").GetString());
            Assert.Equal(50, body.RootElement.GetProperty("pageSize").GetInt32());
            Assert.Equal("next+", body.RootElement.GetProperty("continuationToken").GetString());
            Assert.False(body.RootElement.TryGetProperty("attribution", out _));
            return Json("""{"items":[{"id":"00000000-0000-0000-0000-000000000001","fromReference":"a","toReference":"b","relation":"supports","origin":"explicit","evidenceReference":"a","evidenceRevision":1,"context":"","isResolved":true}],"snapshot":1,"isComplete":true,"continuationToken":null}""");
        });

        var result = await new CylonApiClient(http).GetKnowledgeRelationshipsAsync("a", "next+");

        Assert.Single(result.Items);
        Assert.Equal("supports", result.Items[0].Relation);
    }

    [Fact]
    public async Task Detail_SelectLoadsStructuredFieldsAndRelationships()
    {
        using var http = Client(request => request.Method == HttpMethod.Get
            ? Task.FromResult(Json("""{"id":"00000000-0000-0000-0000-000000000001","reference":"architecture/ui","kind":"concept","markdown":"# Body","title":"UI title","description":"UI description","tags":["frontend"],"sources":[{"resource":"src/ui.cs","citationId":"line-2","title":"UI source"}],"type":"Architecture","lifecycle":"stable","revision":1,"contentHash":"hash","createdAt":"2026-11-20T00:00:00Z","isComplete":true,"firstLine":1,"lastLine":1,"indexingState":"indexed"}"""))
            : Task.FromResult(Json("""{"items":[{"id":"00000000-0000-0000-0000-000000000002","fromReference":"architecture/ui","toReference":"architecture/frontend","relation":"supports","origin":"explicit","evidenceReference":"architecture/ui","evidenceRevision":1,"context":"","isResolved":true}],"snapshot":1,"isComplete":true,"continuationToken":null}""")));
        var page = Page(http);

        await Invoke(page, "SelectAsync", "architecture/ui");

        var detail = Field<KnowledgeDocumentReadModel>(page, "_detail");
        Assert.Equal("UI title", detail.Title);
        Assert.Equal("UI description", detail.Description);
        Assert.Equal(new[] { "frontend" }, detail.Tags);
        Assert.Equal("src/ui.cs", Assert.Single(detail.Sources).Resource);
        Assert.Equal("supports", Assert.Single(Field<KnowledgeRelationshipReadModel[]>(page, "_relationships")).Relation);
    }

    [Fact]
    public async Task Detail_RelationshipFailureKeepsDocumentAndShowsRetryError()
    {
        using var http = Client(request => request.Method == HttpMethod.Get
            ? Task.FromResult(Json("""{"reference":"architecture/ui","markdown":"# Body","title":"UI title","description":"UI description","tags":[],"sources":[],"type":null,"revision":1,"isComplete":true,"indexingState":"indexed"}"""))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"title":"Relationship read failed","code":"relationship_missing","detail":"The relationship query failed."}""", Encoding.UTF8, "application/problem+json")
            }));
        var page = Page(http);

        await Invoke(page, "SelectAsync", "architecture/ui");

        Assert.Equal("UI title", Field<KnowledgeDocumentReadModel>(page, "_detail").Title);
        Assert.Contains("relationship_missing", Field<string>(page, "_relationshipError"));
        Assert.False(Field<bool>(page, "_relationshipsLoading"));
        Assert.False(Field<bool>(page, "_loading"));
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
        using var http = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/by-reference")
            ? ++calls switch
            {
                1 => Task.FromResult(Json("""{"reference":"a","markdown":"First","revision":2,"isComplete":false,"continuationToken":"more"}""")),
                2 => Task.FromException<HttpResponseMessage>(new TaskCanceledException()),
                _ => Task.FromResult(Json("""{"reference":"a","markdown":"Last","revision":2,"isComplete":true}"""))
            }
            : Task.FromResult(Json("""{"items":[],"snapshot":1,"isComplete":true,"continuationToken":null}""")));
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

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"items":null,"snapshot":1,"isComplete":true}""")]
    [InlineData("""{"items":[null],"snapshot":1,"isComplete":true}""")]
    [InlineData("""{"items":[{}],"snapshot":1,"isComplete":true}""")]
    public async Task Detail_InvalidRelationshipResponseCanRetryToAValidEmptyPage(string invalidBody)
    {
        var relationshipCalls = 0;
        using var http = Client(request => Task.FromResult(Json(request.Method == HttpMethod.Get
            ? """{"reference":"a","markdown":"# Body","title":"UI title","tags":[],"sources":[],"revision":1,"isComplete":true}"""
            : ++relationshipCalls == 1 ? invalidBody : """{"items":[],"snapshot":1,"isComplete":true}""")));
        var page = Page(http);

        await Invoke(page, "SelectAsync", "a");

        Assert.Contains("invalid relationship response", Field<string>(page, "_relationshipError"));
        Assert.False(Field<bool>(page, "_relationshipsLoading"));
        Assert.Equal("# Body", Field<string>(page, "_markdown"));

        await Invoke(page, "RetryRelationshipsAsync");

        Assert.Null(Field<string?>(page, "_relationshipError"));
        Assert.Empty(Field<KnowledgeRelationshipReadModel[]>(page, "_relationships"));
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
    private sealed class DirectHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string expectedWorkspace = "db681607-b1a4-4fd9-8b6e-84a63891a1db";
            if (request.RequestUri!.AbsolutePath == "/api/workspaces/main")
                return Task.FromResult(Json(JsonSerializer.Serialize(new { id = expectedWorkspace })));
            Assert.Equal(expectedWorkspace, Assert.Single(request.Headers.GetValues(KnowledgeWorkspaceIdentity.Header)));
            return send(request);
        }
    }
}
