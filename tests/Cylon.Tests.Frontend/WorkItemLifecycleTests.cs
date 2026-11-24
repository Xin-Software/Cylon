using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemLifecycleTests
{
    [Theory]
    [InlineData(WorkItemStatus.Backlog, null, "Mark ready")]
    [InlineData(WorkItemStatus.Ready, null, "Start execution")]
    [InlineData(WorkItemStatus.Rejected, null, "Start execution")]
    [InlineData(WorkItemStatus.InProgress, null, "Complete attempt")]
    [InlineData(WorkItemStatus.AwaitingReview, WorkExecutionOutcome.Succeeded, "Record criterion review")]
    [InlineData(WorkItemStatus.AwaitingReview, WorkExecutionOutcome.Failed, "Record failure review")]
    [InlineData(WorkItemStatus.AwaitingReview, WorkExecutionOutcome.Abandoned, "Record failure review")]
    [InlineData(WorkItemStatus.Blocked, null, "Unblock to ready")]
    [InlineData(WorkItemStatus.Blocked, WorkExecutionOutcome.Succeeded, "Review this attempt")]
    [InlineData(WorkItemStatus.Done, null, "This state is terminal.")]
    [InlineData(WorkItemStatus.Cancelled, null, "This state is terminal.")]
    public async Task CurrentStatus_RendersSupportedActionAndPreventsUnsafeCancellation(
        WorkItemStatus status, WorkExecutionOutcome? outcome, string expected)
    {
        var executionId = Guid.NewGuid();
        var mismatch = status == WorkItemStatus.Blocked && outcome.HasValue;
        var item = Item() with
        {
            Status = status,
            CurrentExecutionId = mismatch || status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? executionId : null,
            VerificationCriteria = [new(Guid.NewGuid(), "Verify the result", VerificationMethod.Manual, null)]
        };
        using var http = Http(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions"))
                return Task.FromResult(Json(new { items = new[]
                {
                    new WorkExecutionReadModel(executionId, item.Id, Guid.NewGuid(),
                        Cylon.Application.Contracts.WorkActors.WorkActorKind.Human, 1, null, mismatch ? "observed-model" : null, 1,
                        DateTimeOffset.UtcNow, outcome is null ? null : DateTimeOffset.UtcNow, outcome,
                        outcome is null ? null : "Attempt complete",
                        new(Cylon.Application.Contracts.AttributionKind.Human, null,
                            Cylon.Application.Contracts.AttributionSource.Caller), RequestedModel: mismatch ? "route-alias" : null)
                } }));
            if (request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(item);
            response.Headers.ETag = new("\"1\"");
            return Task.FromResult(response);
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new CylonApiClient(http));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<WorkItemLifecycle>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Item"] = item }));
            return content.ToHtmlString();
        });

        Assert.Contains(expected, html);
        if (mismatch)
        {
            Assert.Contains("Authorize retry", html);
            Assert.Contains("route-alias", html);
            Assert.Contains("observed-model", html);
            Assert.DoesNotContain("Unblock to ready", html);
            Assert.DoesNotContain("Cancel work item", html);
            Assert.DoesNotContain("Record criterion review", html);
        }

        Assert.Contains("EXECUTION HISTORY", html);
        Assert.Contains("REVIEW HISTORY", html);
        Assert.Contains("Lifecycle actions send an unverified human caller claim and do not require actor setup.", html);
        Assert.DoesNotContain("configured browser actor", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("active actor", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recorded executor", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(">Block work item<", html);
        if (status == WorkItemStatus.AwaitingReview && outcome is WorkExecutionOutcome.Failed or WorkExecutionOutcome.Abandoned)
        {
            Assert.Contains("Unresolved: block after this execution", html);
            Assert.Contains("Record an Unresolved review to block this item after the execution discovered a blocker.", html);
        }
        if (status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview)
        {
            Assert.Contains("<select", html);
            Assert.DoesNotContain("mud-select", html);
        }
        if (status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview or WorkItemStatus.Done or WorkItemStatus.Cancelled)
            Assert.DoesNotContain("Cancel work item", html);
        if (status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
        {
            Assert.DoesNotContain("Start execution", html);
            Assert.DoesNotContain("Record criterion review", html);
        }
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(409, true)]
    [InlineData(412, true)]
    [InlineData(500, true)]
    public async Task RejectedMutation_PreservesDraftAndRequiresReloadForConflictsOrUnknownOutcomes(int status, bool locks)
    {
        var writes = 0;
        var notifications = 0;
        using var http = Http(request =>
        {
            writes++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent("""{"title":"Rejected action","detail":"Check the item","code":"invalid_request","traceId":"trace-test"}""",
                    Encoding.UTF8, "application/problem+json")
            });
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ => notifications++));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));
        Set(component, "_reason", "Keep this reason");

        await Invoke(component, "CancelAsync");

        Assert.Equal(1, writes);
        Assert.Equal(0, notifications);
        Assert.Equal("Keep this reason", Field<string>(component, "_reason"));
        Assert.Equal(locks, Field<bool>(component, "_refreshRequired"));
        Assert.False(Field<bool>(component, "_busy"));
        Assert.Contains("trace-test", Field<string>(component, "_error"));
        Assert.Null(Field<string?>(component, "_notice"));
        if (locks)
        {
            await Invoke(component, "CancelAsync");
            Assert.Equal(1, writes);
        }
    }

    [Fact]
    public async Task MutationTimeoutAndFailedReload_KeepControlsLockedAndDraftsIntact()
    {
        using var http = Http(_ => Task.FromException<HttpResponseMessage>(new TaskCanceledException()));
        var component = Component(http);
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));
        Set(component, "_reason", "Keep this reason");

        await Invoke(component, "CancelAsync");
        Assert.Contains("unknown", Field<string>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        await Invoke(component, "ReloadAsync");

        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.False(Field<bool>(component, "_busy"));
        Assert.Equal("Keep this reason", Field<string>(component, "_reason"));
    }

    [Fact]
    public async Task SuccessfulMutation_RefreshesItemAndHistoriesBeforeReportingSuccess()
    {
        var paths = new List<string>();
        var notifications = 0;
        using var http = Http(request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("\"1\"", request.Headers.IfMatch.Single().ToString());
                return Task.FromResult(Json(new { id = Item().Id }));
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/executions") || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(Item() with { Version = 2, Status = WorkItemStatus.Ready });
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ => notifications++));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));

        await Invoke(component, "MarkReadyAsync");

        Assert.Equal(4, paths.Count);
        Assert.Equal(1, notifications);
        Assert.Equal(WorkItemStatus.Ready, Field<Versioned<WorkItemReadModel>>(component, "_current").Value.Status);
        Assert.Equal("\"2\"", Field<Versioned<WorkItemReadModel>>(component, "_current").ETag);
        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.NotNull(Field<string?>(component, "_notice"));
    }

    [Fact]
    public async Task SuccessfulWriteWithFailedRefresh_DoesNotReportSuccessOrPermitAnotherWrite()
    {
        var writes = 0;
        var notifications = 0;
        using var http = Http(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                writes++;
                return Task.FromResult(Json(new { id = Item().Id }));
            }
            return Task.FromException<HttpResponseMessage>(new HttpRequestException());
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ => notifications++));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));
        await Invoke(component, "MarkReadyAsync");
        await Invoke(component, "MarkReadyAsync");

        Assert.Equal(1, writes);
        Assert.Equal(1, notifications);
        Assert.Null(Field<string?>(component, "_notice"));
        Assert.True(Field<bool>(component, "_refreshRequired"));
    }

    [Fact]
    public async Task InvalidResponseAfterAcceptedMutation_ReportsErrorAndLaterReloadRecovers()
    {
        var itemReads = 0;
        var writes = 0;
        var notifications = 0;
        using var http = Http(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                writes++;
                return Task.FromResult(Json(new { id = Item().Id }));
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions")
                || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            if (++itemReads == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{", Encoding.UTF8, "application/json")
                });
            var response = Json(Item() with { Version = 2, Status = WorkItemStatus.Ready });
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ => notifications++));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));

        await Invoke(component, "MarkReadyAsync");

        Assert.Equal(1, writes);
        Assert.Equal(1, notifications);
        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.False(Field<bool>(component, "_busy"));
        Assert.Null(Field<string?>(component, "_notice"));
        Assert.Contains("invalid response", Field<string>(component, "_error"), StringComparison.OrdinalIgnoreCase);

        await Invoke(component, "ReloadAsync");

        Assert.Equal(2, notifications);
        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.Null(Field<string?>(component, "_error"));
        Assert.Equal(WorkItemStatus.Ready, Field<Versioned<WorkItemReadModel>>(component, "_current").Value.Status);
    }

    [Fact]
    public async Task InvalidResponseDuringReload_ReportsErrorAndAllowsLaterRecovery()
    {
        var itemReads = 0;
        using var http = Http(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions")
                || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(Item());
            if (++itemReads > 1)
                response.Headers.ETag = new("\"1\"");
            return Task.FromResult(response);
        });
        var component = Component(http);

        await Invoke(component, "ReloadAsync");

        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.False(Field<bool>(component, "_busy"));
        Assert.Contains("invalid response", Field<string>(component, "_error"), StringComparison.OrdinalIgnoreCase);

        await Invoke(component, "ReloadAsync");

        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.Null(Field<string?>(component, "_error"));
    }

    [Fact]
    public async Task ManualReload_AfterAcceptedWriteAndFailedRefresh_NotifiesParentOnlyAfterRecovery()
    {
        var notifications = 0;
        var failReads = true;
        using var http = Http(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(new { id = Item().Id }));
            if (failReads)
                return Task.FromException<HttpResponseMessage>(new HttpRequestException());
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions")
                || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(Item() with { Version = 2, Status = WorkItemStatus.Ready });
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ => notifications++));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));

        await Invoke(component, "MarkReadyAsync");
        var notificationsAfterWrite = notifications;
        await Invoke(component, "ReloadAsync");

        Assert.Equal(notificationsAfterWrite, notifications);
        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.Null(Field<string?>(component, "_notice"));

        failReads = false;
        await Invoke(component, "ReloadAsync");

        Assert.Equal(notificationsAfterWrite + 1, notifications);
        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.Null(Field<string?>(component, "_notice"));
        Assert.Null(Field<string?>(component, "_error"));
        Assert.Equal(WorkItemStatus.Ready, Field<Versioned<WorkItemReadModel>>(component, "_current").Value.Status);
    }

    [Theory]
    [InlineData("ReloadAsync", "OnItemRefreshed")]
    [InlineData("MarkReadyAsync", "OnItemRefreshed")]
    public async Task SuccessfulRefresh_WithThrowingCallback_DoesNotReportResponseErrorOrRequireReload(
        string action, string callback)
    {
        using var http = Http(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(new { id = Item().Id }));
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions")
                || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(Item() with { Version = 2, Status = WorkItemStatus.Ready });
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        });
        var component = Component(http);
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));
        var failure = new InvalidOperationException("Callback failed.");
        if (callback == "OnItemRefreshed")
            typeof(WorkItemLifecycle).GetProperty(callback)!.SetValue(component,
                EventCallback.Factory.Create<WorkItemReadModel>(new object(), _ => throw failure));
        else
            typeof(WorkItemLifecycle).GetProperty(callback)!.SetValue(component,
                EventCallback.Factory.Create<Guid[]?>(new object(), _ => throw failure));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke(component, action));

        Assert.Same(failure, exception);
        Assert.Null(Field<string?>(component, "_error"));
        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.False(Field<bool>(component, "_busy"));
        Assert.Equal("\"2\"", Field<Versioned<WorkItemReadModel>>(component, "_current").ETag);
    }

    [Fact]
    public async Task AcceptedMutation_WhenParentRefreshFails_RequiresReloadAndRecovers()
    {
        var notifications = 0;
        using var http = Http(request =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(new { id = Item().Id }));
            if (request.RequestUri!.AbsolutePath.EndsWith("/executions") || request.RequestUri.AbsolutePath.EndsWith("/reviews"))
                return Task.FromResult(Json(new { items = Array.Empty<object>() }));
            var response = Json(Item() with { Version = 2, Status = WorkItemStatus.Ready });
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        });
        var component = Component(http);
        typeof(WorkItemLifecycle).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), _ =>
            {
                if (++notifications == 1) throw new HttpRequestException("Failed");
            }));
        Set(component, "_current", new Versioned<WorkItemReadModel>(Item(), "\"1\""));
        await Invoke(component, "MarkReadyAsync");
        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.Contains("accepted", Field<string>(component, "_error"));
        await (Task)typeof(WorkItemLifecycle).GetMethod("LoadCurrentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(component, [false])!;
        Assert.True(Field<bool>(component, "_refreshRequired"));
        Assert.Contains("accepted", Field<string>(component, "_error"));
        await Invoke(component, "ReloadAsync");
        Assert.False(Field<bool>(component, "_refreshRequired"));
        Assert.Equal(2, notifications);
    }

    private static WorkItemLifecycle Component(HttpClient http)
    {
        var component = new WorkItemLifecycle();
        typeof(WorkItemLifecycle).GetProperty("Item")!.SetValue(component, Item());
        typeof(WorkItemLifecycle).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(component, new CylonApiClient(http));
        Set(component, "_refreshRequired", false);
        return component;
    }

    private static WorkItemReadModel Item() => new(Guid.Parse("11111111-1111-4111-8111-111111111111"),
        null, "Work", "Description", 1, WorkItemStatus.Backlog, WorkItemKind.Implementation, [], [],
        DateTimeOffset.UtcNow, null, null, 0);

    private static void Set(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static Task Invoke(object target, string name) =>
        (Task)target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null)!;
    private static HttpClient Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { BaseAddress = new Uri("http://localhost/") };
    private static HttpResponseMessage Json<T>(T value)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: options) };
    }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request);
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
