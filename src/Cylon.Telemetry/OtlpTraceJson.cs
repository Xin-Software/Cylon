using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using OpenTelemetry.Proto.Trace.V1;

internal static class OtlpTraceJson
{
    private const int MaxDepth = 256;
    public static readonly JsonSerializerOptions SerializationOptions = new() { MaxDepth = MaxDepth };
    private static readonly JsonFormatter Formatter = new(JsonFormatter.Settings.Default.WithFormatEnumsAsIntegers(true));

    public static JsonNode Format(ResourceSpans resource)
    {
        var payload = JsonNode.Parse(Formatter.Format(resource), documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth })!;
        var span = resource.ScopeSpans[0].Spans[0];
        var spanJson = payload["scopeSpans"]![0]!["spans"]![0]!;

        // OTLP JSON uses hexadecimal for trace and span identifiers.
        WriteIdentifiers(spanJson, span.TraceId, span.SpanId);
        if (!span.ParentSpanId.IsEmpty)
            spanJson["parentSpanId"] = Convert.ToHexStringLower(span.ParentSpanId.Span);
        for (var i = 0; i < span.Links.Count; i++)
            WriteIdentifiers(spanJson["links"]![i]!, span.Links[i].TraceId, span.Links[i].SpanId);
        return payload;
    }

    private static void WriteIdentifiers(JsonNode node, ByteString traceId, ByteString spanId)
    {
        if (!traceId.IsEmpty) node["traceId"] = Convert.ToHexStringLower(traceId.Span);
        if (!spanId.IsEmpty) node["spanId"] = Convert.ToHexStringLower(spanId.Span);
    }
}
