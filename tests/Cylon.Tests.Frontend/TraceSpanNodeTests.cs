using System.Text.Json;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;

namespace Cylon.Tests.Frontend;

public sealed class TraceSpanNodeTests
{
    [Fact]
    public void Valid_span_payload_returns_expected_payload_parent_and_name()
    {
        using var document = JsonDocument.Parse("""
            {"scopeSpans":[{"spans":[{"name":"child span","parentSpanId":"parent"}]}]}
            """);
        var node = Node(document.RootElement);

        Assert.Equal(JsonValueKind.Object, node.SpanPayload.ValueKind);
        Assert.Equal("child span", node.SpanPayload.GetProperty("name").GetString());
        Assert.Equal("parent", node.ParentId);
        Assert.Equal("child span", node.Name);
    }

    [Fact]
    public void Missing_payload_falls_back_without_throwing()
    {
        var node = Node(default);

        Assert.Equal(JsonValueKind.Undefined, node.SpanPayload.ValueKind);
        Assert.Null(node.ParentId);
        Assert.Equal("span", node.Name);
    }

    [Fact]
    public void Null_payload_falls_back_without_throwing()
    {
        using var document = JsonDocument.Parse("null");
        var node = Node(document.RootElement);

        Assert.Equal(JsonValueKind.Undefined, node.SpanPayload.ValueKind);
        Assert.Null(node.ParentId);
        Assert.Equal("span", node.Name);
    }

    [Theory]
    [InlineData("""{"scopeSpans":{}}""")]
    [InlineData("""{"scopeSpans":["scope"]}""")]
    [InlineData("""{"scopeSpans":[{"spans":{}}]}""")]
    public void Unexpected_scope_or_span_kinds_fall_back_without_throwing(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var node = Node(document.RootElement);

        Assert.Equal(JsonValueKind.Undefined, node.SpanPayload.ValueKind);
        Assert.Null(node.ParentId);
        Assert.Equal("span", node.Name);
    }

    [Theory]
    [InlineData("""{"scopeSpans":[{"spans":[{"name":12,"parentSpanId":34}]}]}""")]
    [InlineData("""{"scopeSpans":[{"spans":[{"name":{"text":"child"},"parentSpanId":{"id":"parent"}}]}]}""")]
    public void Non_string_parent_and_name_fall_back_without_throwing(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var node = Node(document.RootElement);

        Assert.Equal(JsonValueKind.Object, node.SpanPayload.ValueKind);
        Assert.Null(node.ParentId);
        Assert.Equal("span", node.Name);
    }

    private static TraceSpanNode Node(JsonElement payload) =>
        new(new TraceSpan("trace", "span", "1", 1, payload));
}
