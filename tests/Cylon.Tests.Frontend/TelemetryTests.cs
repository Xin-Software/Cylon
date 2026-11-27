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
        Assert.Contains("Purge all traces", html);
        Assert.Contains("all projects and senders", html);
        Assert.Contains("Buffered traces may appear", html);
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
    public async Task Trace_detail_shows_missing_parent_and_span()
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
        Assert.Contains("Load more spans", html);
    }

    [Fact]
    public async Task Trace_detail_loads_spans_with_deeply_nested_attributes()
    {
        using var client = new HttpClient(new NestedSpanResponse()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["TraceId"] = "trace" });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TraceDetail>(parameters)).ToHtmlString());
        Assert.Contains("nested attribute span", html);
    }

    private sealed class NestedSpanResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var value = """{"stringValue":"leaf"}""";
            for (var level = 0; level < 30; level++)
                value = "{\"arrayValue\":{\"values\":[" + value + "]}}";

            const string start = """
                {"items":[{"traceId":"trace","spanId":"span","startTime":"1","firstReceipt":1,
                "payload":{"scopeSpans":[{"spans":[{"name":"nested attribute span",
                "attributes":[{"key":"nested.custom","value":
                """;
            const string end = "}]}]}]}}],\"nextCursor\":null}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(start + value + end, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task Large_trace_with_cycles_and_missing_parents_renders_without_excessive_delay()
    {
        using var client = new HttpClient(new LargeSpanResponse()) { BaseAddress = new Uri("http://localhost") };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["TraceId"] = "trace" });
        var started = System.Diagnostics.Stopwatch.StartNew();
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TraceDetail>(parameters)).ToHtmlString());
        Assert.Contains("span-3999", html);
        Assert.Contains("Missing parent: missing", html);
        Assert.Contains("Cycle in parent links", html);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"Rendering took {started.Elapsed}.");
    }

    private sealed class LargeSpanResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var items = Enumerable.Range(0, 4000).Select(i => new {
                traceId = "trace", spanId = $"span-{i}", startTime = "1", firstReceipt = 1,
                payload = new { scopeSpans = new[] { new { spans = new[] { new {
                    name = $"span-{i}", parentSpanId = i == 0 ? "missing" : i == 1 ? "span-2" : i == 2 ? "span-1" : "span-0"
                } } } } }
            }).ToArray();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { items, nextCursor = (string?)null }) });
        }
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
