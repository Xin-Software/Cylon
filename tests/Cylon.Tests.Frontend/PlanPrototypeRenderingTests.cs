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
using System.Text.RegularExpressions;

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
    public async Task MissingOrUnsupportedVariant_RendersProductionPlanPanel(string query)
    {
        var html = await RenderPlanInspectorAsync(query);

        Assert.Contains("role=\"tablist\"", html);
        Assert.Contains("Content", html);
        Assert.Contains("Checklist", html);
        Assert.Contains("CONTENT · REVISION", html);
        Assert.Contains("PLAN ACCEPTANCE", html);
        Assert.DoesNotContain("PROTOTYPE", html);
    }

    [Fact]
    public async Task ProductionIgnoresVariantQueryAndRendersSelectedCLayout()
    {
        var html = await RenderPlanInspectorAsync("?variant=C", "Production");

        Assert.Contains("plan-editor-summary", html);
        Assert.Contains("plan-editor-edit-button", html);
        Assert.Contains("plan-editor-tabs", html);
        Assert.DoesNotContain("PROTOTYPE", html);

        var contentTab = FindTag(html, "button", "id", "plan-[^\"]+-content-tab");
        var checklistTab = FindTag(html, "button", "id", "plan-[^\"]+-checklist-tab");
        var contentPanel = FindTag(html, "section", "id", "plan-[^\"]+-content-panel");
        var checklistPanel = FindTag(html, "section", "id", "plan-[^\"]+-checklist-panel");
        Assert.Equal(Attribute(contentTab, "id"), Attribute(contentPanel, "aria-labelledby"));
        Assert.Equal(Attribute(contentPanel, "id"), Attribute(contentTab, "aria-controls"));
        Assert.Equal(Attribute(checklistTab, "id"), Attribute(checklistPanel, "aria-labelledby"));
        Assert.Equal(Attribute(checklistPanel, "id"), Attribute(checklistTab, "aria-controls"));
        Assert.Equal("true", Attribute(contentTab, "aria-selected"));
        Assert.Equal("false", Attribute(checklistTab, "aria-selected"));
        Assert.Equal("0", Attribute(contentTab, "tabindex"));
        Assert.Equal("-1", Attribute(checklistTab, "tabindex"));
        Assert.DoesNotContain("hidden", contentPanel);
        Assert.Contains("hidden", checklistPanel);
    }

    private static string FindTag(string html, string tag, string attribute, string valuePattern)
    {
        var match = Regex.Match(html, $"<{tag}\\b(?=[^>]*\\b{attribute}=\"{valuePattern}\")[^>]*>");
        Assert.True(match.Success, $"Could not find {tag} with {attribute} matching {valuePattern}.");
        return match.Value;
    }

    private static string Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $"\\b{name}=\"([^\"]*)\"");
        Assert.True(match.Success, $"Could not find {name} on {tag}.");
        return match.Groups[1].Value;
    }

    private static async Task<string> RenderPlanInspectorAsync(string query, string environment = "Development")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager>(new TestNavigationManager(
            $"http://localhost/work-items{query}"));
        services.AddSingleton<IWebAssemblyHostEnvironment>(new TestWebAssemblyHostEnvironment(environment));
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

    private sealed class TestWebAssemblyHostEnvironment(string environment) : IWebAssemblyHostEnvironment
    {
        public string Environment => environment;

        public string BaseAddress => "http://localhost/";
    }
}
