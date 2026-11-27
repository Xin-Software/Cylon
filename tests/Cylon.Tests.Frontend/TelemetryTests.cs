using System.Net;
using System.Net.Http.Json;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cylon.Tests.Frontend;

public sealed class TelemetryTests
{
    [Fact]
    public async Task Trace_list_shows_recent_traces_and_refresh_control()
    {
        using var client = new HttpClient(new TraceResponse()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Telemetry>(ParameterView.Empty)).ToHtmlString());
        Assert.Contains("Refresh", html);
        Assert.Contains("Trace ID", html);
        Assert.Contains("newer-trace", html);
        Assert.True(html.IndexOf("newer-trace", StringComparison.Ordinal) < html.IndexOf("older-trace", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Storage_failure_is_visible_on_the_telemetry_page()
    {
        using var client = new HttpClient(new FailureResponse()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Telemetry>(ParameterView.Empty)).ToHtmlString());
        Assert.Contains("Telemetry storage is unavailable", html);
        Assert.Contains("Refresh", html);
    }

    private sealed class FailureResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task Trace_query_is_global_and_preserves_filters_and_cursor()
    {
        using var handler = new CaptureResponse();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var api = new CylonApiClient(client) { ProjectId = Guid.NewGuid() };
        await api.ListTracesAsync("0123456789abcdef0123456789abcdef", "100", "200", "a+b/=");
        Assert.Equal("?pageSize=50&traceId=0123456789abcdef0123456789abcdef&startFrom=100&startBefore=200&cursor=a%2Bb%2F%3D", handler.Query);
        Assert.False(handler.HasProject);
    }

    private sealed class CaptureResponse : HttpMessageHandler
    {
        public string? Query { get; private set; }
        public bool HasProject { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Query = request.RequestUri!.Query;
            HasProject = request.Headers.Contains("X-Cylon-Project");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { items = Array.Empty<object>(), nextCursor = (string?)null }) });
        }
    }

    private sealed class TraceResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/telemetry/traces", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { items = new[] {
                    new { traceId = "newer-trace", latestStartTime = "2000000000", matchingSpanCount = 2 },
                    new { traceId = "older-trace", latestStartTime = "1000000000", matchingSpanCount = 1 }
                }, nextCursor = (string?)null })
            });
        }
    }
}
