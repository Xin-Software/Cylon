using System.Reflection;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Components.WorkItems;
using Cylon.Frontend.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemDetailsTests
{
    [Fact]
    public async Task Card_EmphasizesTitleWithoutFullIdentifierAndSelectsTheCorrectItem()
    {
        var item = new WorkItemReadModel(Guid.Parse("11111111-1111-4111-8111-111111111111"), null,
            "A long title with <escaped content> that must remain readable without competing identifiers",
            "Description", 1, WorkItemStatus.Ready, WorkItemKind.Implementation, [], [],
            DateTimeOffset.UtcNow, null, null, 0);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<WorkItemStatusSection>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Status"] = item.Status,
                    ["Items"] = new[] { item },
                    ["SelectedItemId"] = item.Id
                }));
            return content.ToHtmlString();
        });
        Assert.Contains("A long title with &lt;escaped content&gt;", html);
        Assert.DoesNotContain(item.Id.ToString(), html);
        Assert.Contains("work-item-card-title", html);
        Assert.Contains("work-item-card-selected", html);
        Assert.Contains("Implementation", html);
        Assert.Contains("aria-haspopup=\"dialog\"", html);

        WorkItemReadModel? selected = null;
        var section = new WorkItemStatusSection();
        typeof(WorkItemStatusSection).GetProperty("OnItemSelected")!.SetValue(section,
            EventCallback.Factory.Create<WorkItemReadModel>(new object(), value => selected = value));
        await (Task)typeof(WorkItemStatusSection).GetMethod("SelectAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(section, [item])!;
        Assert.Same(item, selected);
    }

    [Fact]
    public async Task Details_PreservesCompleteExistingValuesAndEscapesContent()
    {
        var id = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var parent = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var dependency = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var item = new WorkItemReadModel(id, parent, "Work title", "First line\n<script>not code</script>", 19,
            WorkItemStatus.Backlog, WorkItemKind.Implementation, [dependency],
            [new(Guid.NewGuid(), "Verify complete description", VerificationMethod.AgentReview, "Check every value")],
            DateTimeOffset.UtcNow, null, null, 3);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<WorkItemDetails>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Item"] = item }));
            return content.ToHtmlString();
        });
        foreach (var value in new[] { "Work title", id.ToString(), parent.ToString(), dependency.ToString(),
                     "First line", "&lt;script&gt;not code&lt;/script&gt;", "19", "3",
                     "Verify complete description", "AgentReview", "Check every value" })
            Assert.Contains(value, html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public async Task Panel_EscapeClosesButOtherKeysDoNot()
    {
        var closed = 0;
        var panel = new WorkItemPanel();
        typeof(WorkItemPanel).GetProperty("OnClose")!.SetValue(panel, EventCallback.Factory.Create(new object(), () => closed++));
        var handler = typeof(WorkItemPanel).GetMethod("HandleKeyAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)handler.Invoke(panel, [new KeyboardEventArgs { Key = "Tab" }])!;
        Assert.Equal(0, closed);
        await (Task)handler.Invoke(panel, [new KeyboardEventArgs { Key = "Escape" }])!;
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Navigation_RecognizesRootAsWorkItems()
    {
        var match = typeof(WorkItemsNavLink).GetMethod("ShouldMatch", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.True((bool)match.Invoke(new WorkItemsNavLink(), ["http://localhost/"])!);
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
