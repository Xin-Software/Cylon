using Cylon.Application.Contracts.Plans;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class PlanPrototypeRenderingTests
{
#if DEBUG
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData("C")]
    public async Task DevelopmentVariant_RendersSelectedPlan(string variant)
    {
        var html = await RenderPlanInspectorAsync($"?variant={variant}");

        Assert.Contains("Prototype render fixture", html);
        Assert.Contains("Content", html);
        Assert.Contains("Checklist", html);
        Assert.Contains("PROTOTYPE", html);
    }
#endif

    [Theory]
    [InlineData("")]
    [InlineData("?variant=unsupported")]
    public async Task MissingOrUnsupportedVariant_RendersStandardPlanEditor(string query)
    {
        var html = await RenderPlanInspectorAsync(query);

        Assert.Contains("PLAN CONTENT", html);
        Assert.DoesNotContain("PROTOTYPE", html);
    }

    private static async Task<string> RenderPlanInspectorAsync(string query)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager>(new TestNavigationManager(
            $"http://localhost/work-items{query}"));
        services.AddSingleton<IWebAssemblyHostEnvironment>(new TestWebAssemblyHostEnvironment());
        services.AddSingleton(new CylonApiClient(new HttpClient()));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var plan = new PlanReadModel(
            Guid.NewGuid(),
            "Prototype render fixture",
            "# Plan content",
            [],
            PlanStatus.Draft,
            1,
            1,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            null);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<WorkItemInspectorPane>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(WorkItemInspectorPane.SelectedPlan)] = new Versioned<PlanReadModel>(plan, "\"1\"")
                }));
            return rendered.ToHtmlString();
        });
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string initialUri)
        {
            Initialize("http://localhost/", initialUri);
        }

        protected override void NavigateToCore(string uri, bool forceLoad) =>
            Uri = ToAbsoluteUri(uri).ToString();

        protected override void NavigateToCore(string uri, NavigationOptions options) =>
            Uri = ToAbsoluteUri(uri).ToString();
    }

    private sealed class TestWebAssemblyHostEnvironment : IWebAssemblyHostEnvironment
    {
        public string Environment => "Development";

        public string BaseAddress => "http://localhost/";
    }
}
