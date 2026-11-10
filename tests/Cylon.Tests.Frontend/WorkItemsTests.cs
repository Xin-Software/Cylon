using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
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

    private static WorkItemReadModel Item(WorkItemStatus status) =>
        new(Guid.NewGuid(), null, $"{status} work", "Description", 1, status, WorkItemKind.Implementation,
            [], [], DateTimeOffset.UtcNow, null, null, 0);

    private static HttpResponseMessage Response(WorkItemReadModel[] items, int? total = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ApiPage<WorkItemReadModel>(1, 100, items.Length, 1, items, total ?? items.Length),
                options: new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                })
        };

    private sealed class Board : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly Activator _activator = new();
        private HtmlRootComponent _root;
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Send { get; set; }

        public Board(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        {
            Send = send;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMudServices();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<IComponentActivator>(_activator);
            services.AddSingleton(new CylonApiClient(new HttpClient(new Handler(request => Send(request)))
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
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
