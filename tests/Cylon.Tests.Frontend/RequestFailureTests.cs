using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts.Plans;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.Plans;
using Cylon.Frontend.Pages;
using Cylon.Frontend.WorkItems;

namespace Cylon.Tests.Frontend;

public sealed class RequestFailureTests
{
    private static readonly Guid PlanId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ItemId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Theory]
    [InlineData("work-items", false)]
    [InlineData("work-items", true)]
    [InlineData("plans", false)]
    [InlineData("plans", true)]
    [InlineData("detail", false)]
    [InlineData("detail", true)]
    public async Task Read_Timeout_ShowsRetryableErrorAndClearsLoading(string page, bool taskCanceled)
    {
        using var http = CreateHttp(_ => Task.FromException<HttpResponseMessage>(Timeout(taskCanceled)));
        var (component, method, error, loading) = CreatePage(page, http);

        await LoadAsync(component, method, page);

        Assert.Contains("timed out", Field<string>(component, error), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("retry", Field<string>(component, error), StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<bool>(component, loading));
    }

    [Theory]
    [InlineData("work-items")]
    [InlineData("plans")]
    [InlineData("detail")]
    public async Task Read_StaleTimeout_CannotReplaceCurrentErrorOrClearCurrentLoading(string page)
    {
        var staleResponse = new TaskCompletionSource<HttpResponseMessage>();
        var currentResponse = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        using var http = CreateHttp(_ => ++calls == 1 ? staleResponse.Task : currentResponse.Task);
        var (component, method, error, loading) = CreatePage(page, http);
        var staleLoad = LoadAsync(component, method, page);
        var currentLoad = LoadAsync(component, method, page);

        staleResponse.SetException(Timeout(true));
        await staleLoad;

        Assert.Null(Field<string?>(component, error));
        Assert.True(Field<bool>(component, loading));
        currentResponse.SetException(Timeout(false));
        await currentLoad;
        Assert.Contains("timed out", Field<string>(component, error), StringComparison.OrdinalIgnoreCase);
        Assert.False(Field<bool>(component, loading));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("task-timeout")]
    [InlineData("network")]
    public async Task Mutation_UncertainFailure_PreservesDraftsClearsBusyAndLocksUntilSuccessfulReload(string failure)
    {
        var calls = 0;
        using var http = CreateHttp(_ =>
        {
            calls++;
            return calls switch
            {
                1 => Task.FromException<HttpResponseMessage>(Failure(failure)),
                2 => Task.FromException<HttpResponseMessage>(Timeout(true)),
                _ => Task.FromResult(PlanResponse())
            };
        });
        var editor = CreateEditor(http);

        await InvokeAsync(editor, "SaveTitleAsync");

        AssertUncertainEditor(editor);
        if (failure != "network")
            Assert.Contains("timed out", Field<string>(editor, "_error"), StringComparison.OrdinalIgnoreCase);
        await InvokeAsync(editor, "SaveBodyAsync");
        Assert.Equal(1, calls);

        await InvokeAsync(editor, "ReloadAsync");

        Assert.Equal(2, calls);
        AssertUncertainEditor(editor);
        Assert.Contains("timed out", Field<string>(editor, "_error"), StringComparison.OrdinalIgnoreCase);
        await InvokeAsync(editor, "SaveBodyAsync");
        Assert.Equal(2, calls);

        await InvokeAsync(editor, "ReloadAsync");

        Assert.Equal(3, calls);
        Assert.True(Property<bool>(editor, "CanEdit"));
        Assert.False(Field<bool>(editor, "_saving"));
        Assert.Equal("\"9\"", Field<string>(editor, "_etag"));
        Assert.Equal(5, Field<PlanReadModel>(editor, "_plan").Revision);
        Assert.Equal("Latest title", Field<string>(editor, "_titleDraft"));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("task-timeout")]
    [InlineData("network")]
    public async Task Mutation_PostSuccessRefreshFailure_PreservesDraftsAndLocksMutations(string failure)
    {
        var calls = 0;
        using var http = CreateHttp(_ => ++calls == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))
            : Task.FromException<HttpResponseMessage>(Failure(failure)));
        var editor = CreateEditor(http);

        await InvokeAsync(editor, "SaveTitleAsync");

        AssertUncertainEditor(editor);
        Assert.Contains("succeeded", Field<string>(editor, "_error"), StringComparison.OrdinalIgnoreCase);
        if (failure != "network")
            Assert.Contains("timed out", Field<string>(editor, "_error"), StringComparison.OrdinalIgnoreCase);
        await InvokeAsync(editor, "SaveBodyAsync");
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Mutation_RefreshPending_KeepsBusyUntilRefreshFinishes()
    {
        var refresh = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        using var http = CreateHttp(_ => ++calls == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))
            : refresh.Task);
        var editor = CreateEditor(http);
        var save = InvokeAsync(editor, "SaveTitleAsync");

        Assert.True(Field<bool>(editor, "_saving"));
        await InvokeAsync(editor, "SaveBodyAsync");
        Assert.Equal(2, calls);
        refresh.SetException(Timeout(true));
        await save;
        AssertUncertainEditor(editor);
    }

    private static void AssertUncertainEditor(PlanEditor editor)
    {
        Assert.False(Field<bool>(editor, "_saving"));
        Assert.False(Property<bool>(editor, "CanEdit"));
        Assert.True(Field<bool>(editor, "_refreshRequired"));
        Assert.Null(Field<string?>(editor, "_success"));
        Assert.NotEmpty(Field<string>(editor, "_error"));
        Assert.Equal("Title draft", Field<string>(editor, "_titleDraft"));
        Assert.Equal("Body draft", Field<string>(editor, "_bodyDraft"));
        Assert.Equal("New item draft", Field<string>(editor, "_newChecklistDraft"));
        Assert.Equal("Item draft", Field<Dictionary<Guid, string>>(editor, "_checklistDrafts")[ItemId]);
        Assert.Equal("\"8\"", Field<string>(editor, "_etag"));
        Assert.Equal(4, Field<PlanReadModel>(editor, "_plan").Revision);
    }

    private static PlanEditor CreateEditor(HttpClient http)
    {
        var editor = new PlanEditor();
        SetProperty(editor, "Api", new CylonApiClient(http));
        SetProperty(editor, "InitialPlan", new Versioned<PlanReadModel>(Plan(), "\"8\""));
        Method(editor, "OnInitialized").Invoke(editor, null);
        SetField(editor, "_titleDraft", "Title draft");
        SetField(editor, "_bodyDraft", "Body draft");
        SetField(editor, "_newChecklistDraft", "New item draft");
        Field<Dictionary<Guid, string>>(editor, "_checklistDrafts")[ItemId] = "Item draft";
        return editor;
    }

    private static (object Component, string Method, string Error, string Loading) CreatePage(
        string page, HttpClient http)
    {
        object component = page == "work-items" ? new WorkItems() : new Plans();
        SetProperty(component, "Api", new CylonApiClient(http));
        if (page == "work-items")
            SetProperty(component, "ViewState", new WorkItemViewState());
        return page switch
        {
            "work-items" => (component, "LoadAsync", "_error", "_loading"),
            "plans" => (component, "LoadPageAsync", "_listError", "_loading"),
            _ => (component, "SelectPlanAsync", "_detailError", "_detailLoading")
        };
    }

    private static Task LoadAsync(object component, string method, string page) =>
        page == "detail" ? InvokeAsync(component, method, PlanId) : InvokeAsync(component, method);

    private static PlanReadModel Plan() => new(
        PlanId, "Original title", "Original body", [new(ItemId, "Original item", false)],
        PlanStatus.Draft, 8, 4, null, null, null, DateTimeOffset.Parse("2026-11-09T00:00:00Z"), null);

    private static HttpResponseMessage PlanResponse()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(
                Plan() with { Title = "Latest title", Version = 9, Revision = 5 }, options: options)
        };
        response.Headers.ETag = new("\"9\"");
        return response;
    }

    private static Exception Failure(string failure) => failure == "network"
        ? new HttpRequestException("Connection lost.")
        : Timeout(failure == "task-timeout");

    private static OperationCanceledException Timeout(bool taskCanceled) => taskCanceled
        ? new TaskCanceledException("The HTTP request timed out.", new TimeoutException())
        : new OperationCanceledException("The HTTP request timed out.", new TimeoutException());

    private static HttpClient CreateHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new StubHandler(send)) { BaseAddress = new Uri("http://localhost/") };

    private static MethodInfo Method(object component, string name) =>
        component.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static Task InvokeAsync(object component, string name, params object[] arguments) =>
        (Task)Method(component, name).Invoke(component, arguments)!;

    private static T Field<T>(object component, string name) =>
        (T)component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component)!;

    private static void SetField(object component, string name, object value) =>
        component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(component, value);

    private static T Property<T>(object component, string name) =>
        (T)component.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component)!;

    private static void SetProperty(object component, string name, object value) =>
        component.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(component, value);

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
