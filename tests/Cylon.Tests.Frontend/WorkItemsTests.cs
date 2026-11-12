using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Cylon.Frontend.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemsTests
{
    [Fact]
    public async Task Board_RendersOnlyPopulatedSectionsInLifecycleOrder()
    {
        await using var board = new Board(_ => Task.FromResult(Response(
            [Item(WorkItemStatus.Done), Item(WorkItemStatus.Backlog), Item(WorkItemStatus.Blocked)])));
        var html = await board.RenderAsync();

        Assert.DoesNotContain("No work items in this status.", html);
        Assert.DoesNotContain(">Ready</", html);
        Assert.DoesNotContain(">Cancelled</", html);
        Assert.True(html.IndexOf(">Backlog<", StringComparison.Ordinal) < html.IndexOf(">Blocked<", StringComparison.Ordinal));
        Assert.True(html.IndexOf(">Blocked<", StringComparison.Ordinal) < html.IndexOf(">Done<", StringComparison.Ordinal));
        Assert.Contains("3 MATCHING", html);
        Assert.Contains("3 TOTAL", html);
    }

    [Fact]
    public async Task Board_GroupsByPlanAndShowsPlanSubtitlesIncludingNoPlan()
    {
        var planId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        await using var board = new Board(
            _ => Task.FromResult(Response([
                Item(WorkItemStatus.Backlog, planId, "Planned backlog"),
                Item(WorkItemStatus.Ready, planId, "Planned ready"),
                Item(WorkItemStatus.Backlog, null, "Unplanned backlog"),
                Item(WorkItemStatus.Done, planId, "Planned done")
            ])),
            _ => Task.FromResult(PlansResponse([Plan(planId, "Alpha plan")])));

        var html = await board.RenderAsync();

        var planHeading = html.IndexOf("work-item-plan-heading", StringComparison.Ordinal);
        var backlog = html.IndexOf($"aria-controls=\"{SectionId(planId, WorkItemStatus.Backlog)}\"", StringComparison.Ordinal);
        var ready = html.IndexOf($"aria-controls=\"{SectionId(planId, WorkItemStatus.Ready)}\"", StringComparison.Ordinal);
        var noPlanHeading = html.IndexOf("work-item-plan-heading", planHeading + 1, StringComparison.Ordinal);
        Assert.True(
            planHeading >= 0 && planHeading < backlog && backlog < ready && ready < noPlanHeading,
            $"Plan heading {planHeading}, backlog {backlog}, ready {ready}, no-plan heading {noPlanHeading}.");
        Assert.Contains("work-item-card-plan\">Alpha plan</span>", html);
        Assert.Contains("work-item-card-plan\">No plan</span>", html);
        Assert.Contains($"work-items-{planId:N}-Done", html);
        Assert.Contains("Unplanned backlog", html);
        Assert.Contains("work-items-11111111111141118111111111111111-Backlog", html);
        Assert.Contains("work-items-unplanned-Backlog", html);
        Assert.Contains("4 MATCHING", html);
    }

    [Fact]
    public async Task Sections_TerminalChoicesRemainIndependentWithinPlanGroups()
    {
        var firstPlan = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var secondPlan = Guid.Parse("22222222-2222-4222-8222-222222222222");
        await using var board = new Board(
            _ => Task.FromResult(Response([
                Item(WorkItemStatus.Done, firstPlan, "First done"),
                Item(WorkItemStatus.Done, secondPlan, "Second done")
            ])),
            _ => Task.FromResult(PlansResponse([Plan(firstPlan, "First"), Plan(secondPlan, "Second")])));
        var html = await board.RenderAsync();

        AssertSectionExpanded(html, SectionId(firstPlan, WorkItemStatus.Done), false);
        AssertSectionExpanded(html, SectionId(secondPlan, WorkItemStatus.Done), false);

        html = await board.InvokeAsync("ToggleSection", (Guid?)firstPlan, WorkItemStatus.Done);

        AssertSectionExpanded(html, SectionId(firstPlan, WorkItemStatus.Done), true);
        AssertSectionExpanded(html, SectionId(secondPlan, WorkItemStatus.Done), false);
    }

    [Fact]
    public async Task Board_PlanLoadFailureShowsErrorInsteadOfTreatingLinkedItemsAsUnplanned()
    {
        var planId = Guid.NewGuid();
        await using var board = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready, planId)])),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = JsonContent.Create(new { title = "Plan list failed", code = "read_failed" })
            }));

        var html = await board.RenderAsync();

        Assert.Contains("Plan list failed", html);
        Assert.Contains("Retry", html);
        Assert.DoesNotContain("No plan", html);
        Assert.DoesNotContain("work-item-card", html);
    }

    [Fact]
    public async Task Board_MissingLinkedPlanShowsErrorInsteadOfTreatingItemAsUnplanned()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response([Item(WorkItemStatus.Ready, Guid.NewGuid())])));

        var html = await board.RenderAsync();

        Assert.Contains("plan details for every linked work item", html);
        Assert.Contains("Retry", html);
        Assert.DoesNotContain("No plan", html);
    }

    [Fact]
    public async Task Board_InvalidPlanResponseShowsExplicitError()
    {
        await using var board = new Board(
            _ => Task.FromResult(Response([])),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{")
            }));

        var html = await board.RenderAsync();

        Assert.Contains("invalid work item or plan data", html);
        Assert.Contains("Retry", html);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public async Task Board_ZeroMatchesShowsOnePageMessageAndKeepsFiltersAndTotals(int total)
    {
        await using var board = new Board(_ => Task.FromResult(Response([], total)));
        var html = await board.RenderAsync();

        Assert.Contains("No work items match the selected filters.", html);
        Assert.DoesNotContain("status-accent", html);
        Assert.DoesNotContain("No work items in this status.", html);
        Assert.Contains("Status filter", html);
        Assert.Contains("Kind filter", html);
        Assert.Contains("0 MATCHING", html);
        Assert.Contains($"{total} TOTAL", html);
    }

    [Fact]
    public async Task Board_LoadingAndFailureDoNotShowEmptyStateAndRetryRestoresItems()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var board = new Board(_ => pending.Task);
        var loading = await board.BeginAsync();
        Assert.Contains("Loading work items.", loading);
        Assert.DoesNotContain("No work items match", loading);
        pending.SetResult(new(HttpStatusCode.InternalServerError)
        {
            Content = JsonContent.Create(new { title = "Read failed", code = "read_failed" })
        });
        var failed = await board.CompleteAsync();
        Assert.Contains("Read failed", failed);
        Assert.Contains("Retry", failed);
        Assert.DoesNotContain("No work items match", failed);
        board.Send = _ => Task.FromResult(Response([Item(WorkItemStatus.Ready)]));
        var restored = await board.InvokeAsync("LoadAsync");
        Assert.Contains(">Ready<", restored);
        Assert.DoesNotContain("Read failed", restored);
    }

    [Fact]
    public async Task Sections_StartWithOnlyTerminalCardsCollapsedAndKeepNamedCountControls()
    {
        var items = Enum.GetValues<WorkItemStatus>().Select(status => Item(status)).ToArray();
        await using var board = new Board(_ => Task.FromResult(Response(items)));
        var html = await board.RenderAsync();

        foreach (var item in items)
        {
            var terminal = item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled;
            AssertSectionExpanded(html, item.Status, !terminal);
            Assert.Equal(!terminal, html.Contains(item.Title, StringComparison.Ordinal));
            Assert.Contains($"id=\"{SectionId(null, item.Status)}\"", html);
        }
        Assert.Contains("Done", html);
        Assert.Contains("Cancelled", html);
        Assert.Equal(8, Regex.Matches(html, "class=\"work-item-section-count\"[^>]*>1<").Count);
    }

    [Fact]
    public async Task Sections_ToggleIndependentlyAndRetainChoicesThroughFiltersAndRefresh()
    {
        var items = new[] { Item(WorkItemStatus.Backlog), Item(WorkItemStatus.Done), Item(WorkItemStatus.Cancelled) };
        await using var board = new Board(request =>
        {
            var query = request.RequestUri!.Query;
            var matching = query.Contains("status=done", StringComparison.Ordinal) ? [items[1]]
                : query.Contains("kind=design", StringComparison.Ordinal) ? Array.Empty<WorkItemReadModel>() : items;
            return Task.FromResult(Response(matching, items.Length));
        });
        await board.RenderAsync();
        var toggled = await board.InvokeAsync("ToggleSection", (Guid?)null, WorkItemStatus.Done);
        AssertSectionExpanded(toggled, WorkItemStatus.Done, true);
        AssertSectionExpanded(toggled, WorkItemStatus.Cancelled, false);
        toggled = await board.InvokeAsync("ToggleSection", (Guid?)null, WorkItemStatus.Backlog);
        AssertSectionExpanded(toggled, WorkItemStatus.Backlog, false);
        AssertSectionExpanded(toggled, WorkItemStatus.Done, true);

        var filtered = await board.InvokeAsync("ChangeStatusAsync", WorkItemStatus.Done);
        Assert.DoesNotContain("work-items-Backlog", filtered);
        AssertSectionExpanded(filtered, WorkItemStatus.Done, true);
        Assert.Contains("1 MATCHING", filtered);
        Assert.Contains("3 TOTAL", filtered);
        await board.InvokeAsync("ChangeStatusAsync", (object?)null);
        var empty = await board.InvokeAsync("ChangeKindAsync", WorkItemKind.Design);
        Assert.DoesNotContain("work-item-section-toggle", empty);
        Assert.Contains("0 MATCHING", empty);
        await board.InvokeAsync("ChangeKindAsync", (object?)null);
        var refreshed = await board.InvokeAsync("LoadAsync");
        AssertSectionExpanded(refreshed, WorkItemStatus.Backlog, false);
        AssertSectionExpanded(refreshed, WorkItemStatus.Done, true);
        AssertSectionExpanded(refreshed, WorkItemStatus.Cancelled, false);
        Assert.Contains("3 MATCHING", refreshed);
        var revealed = await board.InvokeAsync("ToggleSection", (Guid?)null, WorkItemStatus.Cancelled);
        Assert.Contains(items[2].Title, revealed);
        AssertSectionExpanded(revealed, WorkItemStatus.Done, true);
    }

    [Fact]
    public async Task Page_UpdatesSharedUrlContextAndRetainsSelectedItemAcrossFilterAndRefresh()
    {
        var selected = Item(WorkItemStatus.Backlog, title: "Selected work");
        var replacement = Item(WorkItemStatus.Done, title: "Other work");
        await using var board = new Board(request =>
        {
            if (request.RequestUri!.AbsolutePath == $"/api/work-items/{selected.Id:D}")
                return Task.FromResult(WorkItemResponse(selected));

            var status = request.RequestUri.Query;
            return Task.FromResult(Response(
                status.Contains("status=done", StringComparison.OrdinalIgnoreCase) ? [replacement] : [selected, replacement],
                2));
        }, initialUri: "http://localhost/work-items?keep=retained&view=list&search=term");
        await board.RenderAsync();

        Assert.Equal("list", board.State.Context.View);
        Assert.Equal("term", board.State.Context.SearchText);

        await board.InvokeActionAsync("ToggleSection", (Guid?)null, WorkItemStatus.Done);
        await board.InvokeActionAsync("ToggleDetails", selected);
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.Contains("keep=retained", board.Navigation.Uri);
        Assert.Contains($"item={selected.Id:D}", board.Navigation.Uri);

        await board.InvokeActionAsync("ChangeStatusAsync", WorkItemStatus.Done);
        Assert.Equal(WorkItemStatus.Done, board.State.Context.StatusFilter);
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.Contains("status=done", board.Navigation.Uri);

        await board.InvokeActionAsync("LoadAsync");
        Assert.Equal(selected.Id, board.State.Context.SelectedItemId);
        Assert.Equal(selected.Id, board.SelectedItem?.Id);
        Assert.True(board.State.IsSectionExpanded(SectionId(null, WorkItemStatus.Done), false));

        await board.InvokeActionAsync("ToggleDetails", replacement);
        Assert.Equal(replacement.Id, board.State.Context.SelectedItemId);

        await board.InvokeActionAsync("CloseDetails");
        Assert.Null(board.State.Context.SelectedItemId);
        Assert.DoesNotContain("item=", board.Navigation.Uri);
    }

    private static void AssertSectionExpanded(string html, WorkItemStatus status, bool expanded)
        => AssertSectionExpanded(html, SectionId(null, status), expanded);

    private static void AssertSectionExpanded(string html, string sectionId, bool expanded)
    {
        var control = Regex.Match(html, $"<button[^>]*aria-controls=\"{sectionId}\"[^>]*>").Value;
        Assert.NotEmpty(control);
        Assert.Contains($"aria-expanded=\"{expanded.ToString().ToLowerInvariant()}\"", control);
    }

    private static string SectionId(Guid? planId, WorkItemStatus status) =>
        $"work-items-{planId?.ToString("N") ?? "unplanned"}-{status}";

    private static WorkItemReadModel Item(WorkItemStatus status, Guid? planId = null, string? title = null) =>
        new(Guid.NewGuid(), null, title ?? $"{status} work", "Description", 1, status, WorkItemKind.Implementation,
            [], [], DateTimeOffset.UtcNow, null, null, 0, planId);

    private static PlanReadModel Plan(Guid id, string title) =>
        new(id, title, "", [], PlanStatus.Draft, 1, 1, null, null, null, DateTimeOffset.UtcNow, null);

    private static HttpResponseMessage Response(WorkItemReadModel[] items, int? total = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ApiPage<WorkItemReadModel>(1, 100, items.Length, 1, items, total ?? items.Length),
                options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };

    private static HttpResponseMessage PlansResponse(PlanReadModel[] items) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(
                new ApiPage<PlanReadModel>(1, 100, items.Length, 1, items),
                options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };

    private static HttpResponseMessage WorkItemResponse(WorkItemReadModel item)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(item, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
            })
        };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"1\"");
        return response;
    }

    private sealed class Board : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Activator _activator = new();
        private HtmlRootComponent _root;
        public WorkItemViewState State { get; }
        public TestNavigation Navigation { get; }
        public WorkItemReadModel? SelectedItem =>
            (WorkItemReadModel?)typeof(WorkItems).GetField(
                "_selectedWorkItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_activator.Page);
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Send { get; set; }
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> PlanSend { get; set; }

        public Board(
            Func<HttpRequestMessage, Task<HttpResponseMessage>> send,
            Func<HttpRequestMessage, Task<HttpResponseMessage>>? planSend = null,
            string initialUri = "http://localhost/")
        {
            Send = send;
            PlanSend = planSend ?? (_ => Task.FromResult(PlansResponse([])));
            State = new WorkItemViewState();
            Navigation = new TestNavigation(initialUri);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMudServices();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager>(Navigation);
            services.AddSingleton(State);
            services.AddSingleton<IComponentActivator>(_activator);
            services.AddSingleton(new CylonApiClient(new HttpClient(new Handler(request =>
                request.RequestUri!.AbsolutePath == "/api/plans" ? PlanSend(request) : Send(request)))
            {
                BaseAddress = new("http://localhost/")
            }));
            _provider = services.BuildServiceProvider();
            _renderer = new(_provider, _provider.GetRequiredService<ILoggerFactory>());
        }

        public Task<string> BeginAsync() => _renderer.Dispatcher.InvokeAsync(() =>
        {
            _root = _renderer.BeginRenderingComponent<WorkItems>();
            return _root.ToHtmlString();
        });

        public Task<string> CompleteAsync() => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            await _root.QuiescenceTask;
            return _root.ToHtmlString();
        });

        public async Task<string> RenderAsync()
        {
            await BeginAsync();
            return await CompleteAsync();
        }

        public Task<string> InvokeAsync(string method, params object?[] args) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = typeof(WorkItems).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_activator.Page, args);
                if (result is Task task)
                    await task;
                typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_activator.Page, null);
                await _root.QuiescenceTask;
                return _root.ToHtmlString();
            });

        public Task InvokeActionAsync(string method, params object?[] args) =>
            _renderer.Dispatcher.InvokeAsync(async () =>
            {
                var result = typeof(WorkItems).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_activator.Page, args);
                if (result is Task task)
                    await task;
            });

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    private sealed class Activator : IComponentActivator
    {
        public WorkItems Page { get; private set; } = null!;
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)System.Activator.CreateInstance(componentType)!;
            if (component is WorkItems page)
                Page = page;
            return component;
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string initialUri) => Initialize("http://localhost/", initialUri);
        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }
    }
}
