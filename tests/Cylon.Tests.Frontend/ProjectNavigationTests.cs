using System.Net;
using System.Net.Http.Json;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cylon.Tests.Frontend;

public sealed class ProjectNavigationTests
{
    [Fact]
    public async Task Project_list_links_to_registered_slugs()
    {
        using var client = new HttpClient(new ProjectsHandler()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Projects>(ParameterView.Empty)).ToHtmlString());
        Assert.Contains("Alpha", html);
        Assert.Contains("/projects/alpha", html);
        Assert.Contains("Beta", html);
    }

    [Fact]
    public async Task Unknown_slug_shows_project_not_found()
    {
        using var client = new HttpClient(new ProjectsHandler()) { BaseAddress = new Uri("http://localhost") };
        var api = new CylonApiClient(client) { ProjectId = Guid.NewGuid() };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(api);
        services.AddSingleton<NavigationManager>(new TestNavigationManager());
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["Slug"] = "missing" });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ProjectView>(parameters)).ToHtmlString());
        Assert.Contains("Project not found", html);
        Assert.Null(api.ProjectId);
    }

    [Fact]
    public async Task Independent_clients_keep_project_headers_separate()
    {
        var handler = new WorkHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var alpha = new CylonApiClient(http) { ProjectId = Guid.Parse("11111111-1111-1111-1111-111111111111") };
        var beta = new CylonApiClient(http) { ProjectId = Guid.Parse("22222222-2222-2222-2222-222222222222") };
        await alpha.ListWorkItemsAsync(null, null, 1);
        await beta.ListWorkItemsAsync(null, null, 1);
        await alpha.ListWorkItemsAsync(null, null, 1);
        Assert.Equal(new[] { alpha.ProjectId.ToString(), beta.ProjectId.ToString(), alpha.ProjectId.ToString() }, handler.Projects);
    }

    private sealed class WorkHandler : HttpMessageHandler
    {
        public List<string> Projects { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Projects.Add(request.Headers.GetValues("X-Cylon-Project").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = Array.Empty<object>(), page = 1, pageSize = 100,
                    totalCount = 0, unfilteredTotalCount = 0, totalPages = 0 })
            });
        }
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("http://localhost/", "http://localhost/projects/missing");
    }

    private sealed class ProjectsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = new[] {
                    new { id = Guid.Parse("11111111-1111-1111-1111-111111111111"), name = "Alpha", slug = "alpha" },
                    new { id = Guid.Parse("22222222-2222-2222-2222-222222222222"), name = "Beta", slug = "beta" } } })
            });
    }
}
