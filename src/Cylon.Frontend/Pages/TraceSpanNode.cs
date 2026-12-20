using System.Text.Json;
using Cylon.Frontend.Api;

namespace Cylon.Frontend.Pages;

public sealed class TraceSpanNode(TraceSpan span)
{
    public TraceSpan Span { get; } = span;
    public JsonElement SpanPayload => Span.Payload.ValueKind == JsonValueKind.Object
        && Span.Payload.TryGetProperty("scopeSpans", out var scopes)
        && scopes.ValueKind == JsonValueKind.Array && scopes.GetArrayLength() > 0
        && scopes[0].ValueKind == JsonValueKind.Object
        && scopes[0].TryGetProperty("spans", out var spans)
        && spans.ValueKind == JsonValueKind.Array && spans.GetArrayLength() > 0 ? spans[0] : default;
    public string? ParentId => SpanPayload.ValueKind == JsonValueKind.Object && SpanPayload.TryGetProperty("parentSpanId", out var parent)
        && parent.ValueKind == JsonValueKind.String ? parent.GetString() : null;
    public string Name => SpanPayload.ValueKind == JsonValueKind.Object && SpanPayload.TryGetProperty("name", out var name)
        && name.ValueKind == JsonValueKind.String ? name.GetString() ?? Span.SpanId : Span.SpanId;
}
