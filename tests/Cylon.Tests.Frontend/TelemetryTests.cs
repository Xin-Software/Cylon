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

    [Fact]
    public async Task Trace_detail_shows_missing_parents_and_unknown_payload_fields()
    {
        using var client = new HttpClient(new SpanResponse()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["TraceId"] = "trace" });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TraceDetail>(parameters)).ToHtmlString());
        Assert.Contains("Missing parent: absent", html);
        Assert.Contains("child span", html);
        Assert.Contains("unknown.custom", html);
        Assert.Contains("resource.custom", html);
        Assert.Contains("scope.custom", html);
        Assert.Contains("event.custom", html);
        Assert.Contains("Load more spans", html);
    }

    private sealed class SpanResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/telemetry/traces/trace/spans", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                items = new[] { new { traceId = "trace", spanId = "child", startTime = "1", firstReceipt = 1,
                    payload = new { resource = new { attributes = new[] { new { key = "resource.custom", value = "r" } } },
                        scopeSpans = new[] { new { scope = new { attributes = new[] { new { key = "scope.custom", value = "s" } } },
                            spans = new[] { new { name = "child span", parentSpanId = "absent", attributes = new[] { new { key = "unknown.custom", value = "v" } },
                                events = new[] { new { name = "event.custom" } } } } } } } } }, nextCursor = "more" }) });
        }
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

    [Fact]
    public async Task Span_query_preserves_filters_and_cursor_without_project_context()
    {
        using var handler = new CaptureResponse();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var api = new CylonApiClient(client) { ProjectId = Guid.NewGuid() };
        await api.ListTraceSpansAsync("trace", "100", "200", "a+b/=");
        Assert.Equal("/api/telemetry/traces/trace/spans", handler.Path);
        Assert.Equal("?pageSize=50&startFrom=100&startBefore=200&cursor=a%2Bb%2F%3D", handler.Query);
        Assert.False(handler.HasProject);
    }

    private sealed class CaptureResponse : HttpMessageHandler
    {
        public string? Query { get; private set; }
        public string? Path { get; private set; }
        public bool HasProject { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Query = request.RequestUri!.Query;
            Path = request.RequestUri.AbsolutePath;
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
