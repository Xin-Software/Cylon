using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

namespace Cylon.Tests.Api;

public class TelemetryWriterTests
{
    [Fact]
    public async Task AcceptedSpanRemainsAvailableAfterRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var factory = CreateFactory(path))
            {
                var request = new ExportTraceServiceRequest();
                var resource = new ResourceSpans();
                var scope = new ScopeSpans();
                scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), SpanId = ByteString.CopyFrom(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }), Name = "first", StartTimeUnixNano = 42 });
                resource.ScopeSpans.Add(scope);
                request.ResourceSpans.Add(resource);
                using var content = new ByteArrayContent(request.ToByteArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
                var response = await factory.CreateClient().PostAsync("/v1/traces", content);
                response.EnsureSuccessStatusCode();
            }
            using var restarted = CreateFactory(path);
            var result = await restarted.CreateClient().GetStringAsync("/traces/01000000000000000000000000000000/spans");
            Assert.Contains("first", result);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task DuplicateReplacesPayloadAndLateSpanJoinsTrace()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            var client = factory.CreateClient();
            await Send(client, (1, "original", 20));
            var before = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            var receipt = before.RootElement[0].GetProperty("firstReceipt").GetInt64();
            await Task.Delay(20);
            await Send(client, (1, "intermediate", 25), (1, "replacement", 30), (2, "late", 10));
            var after = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Equal(2, after.RootElement.GetArrayLength());
            Assert.Contains("late", after.RootElement[0].GetRawText());
            Assert.Contains("replacement", after.RootElement[1].GetRawText());
            Assert.DoesNotContain("original", after.RootElement[1].GetRawText());
            Assert.Equal(receipt, after.RootElement[1].GetProperty("firstReceipt").GetInt64());
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    private static async Task Send(HttpClient client, params (byte id, string name, ulong start)[] spans)
    {
        var batch = new ExportTraceServiceRequest();
        var resource = new ResourceSpans();
        var scope = new ScopeSpans();
        foreach (var span in spans)
        {
            var traceId = new byte[16]; traceId[0] = 1;
            var spanId = new byte[8]; spanId[0] = span.id;
            scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(traceId), SpanId = ByteString.CopyFrom(spanId), Name = span.name, StartTimeUnixNano = span.start });
        }
        resource.ScopeSpans.Add(scope);
        batch.ResourceSpans.Add(resource);
        using var content = new ByteArrayContent(batch.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        (await client.PostAsync("/v1/traces", content)).EnsureSuccessStatusCode();
    }

    private static WebApplicationFactory<TelemetryProgram> CreateFactory(string path) =>
        new WebApplicationFactory<TelemetryProgram>().WithWebHostBuilder(builder =>
            builder.UseSetting("Telemetry:DatabasePath", path));
}
