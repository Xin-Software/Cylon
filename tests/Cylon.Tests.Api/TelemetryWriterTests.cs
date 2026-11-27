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

    [Fact]
    public async Task BusyWriterRejectsAnotherRequestWithoutWaitingForSlowSender()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            using var slow = new SlowStream();
            var first = factory.Server.SendAsync(context =>
            {
                context.Request.Method = "POST";
                context.Request.Path = "/v1/traces";
                context.Request.ContentType = "application/x-protobuf";
                context.Request.Body = slow;
            });
            await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                using var next = new ByteArrayContent(Array.Empty<byte>());
                next.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
                using var response = await client.PostAsync("/v1/traces", next).WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }
            finally { slow.Release.TrySetResult(); }
            Assert.Equal(200, (await first).Response.StatusCode);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task StalledSenderTimesOutAndReleasesWriter()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            using var slow = new SlowStream();
            var first = factory.Server.SendAsync(context =>
            {
                context.Request.Method = "POST";
                context.Request.Path = "/v1/traces";
                context.Request.ContentType = "application/x-protobuf";
                context.Request.Body = slow;
            });
            await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                var response = await first.WaitAsync(TimeSpan.FromSeconds(7));
                Assert.Equal(503, response.Response.StatusCode);
                await Send(client, (1, "after-timeout", 1));
            }
            finally { slow.Release.TrySetResult(); }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    private sealed class SlowStream : Stream
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task QueryPreservesResourceScopeSpanAndUnknownFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var trace = new byte[16]; trace[0] = 1;
            var id = new byte[8]; id[0] = 1;
            var span = new Span { TraceId = ByteString.CopyFrom(trace), SpanId = ByteString.CopyFrom(id), Name = "preserved" };
            span.MergeFrom(new byte[] { 0xf8, 0x07, 0x07 });
            var scope = new ScopeSpans { SchemaUrl = "scope-schema", Scope = new() { Name = "scope-name" } };
            scope.MergeFrom(new byte[] { 0xf8, 0x07, 0x08 });
            scope.Spans.Add(span);
            var resource = new ResourceSpans { SchemaUrl = "resource-schema", Resource = new() { DroppedAttributesCount = 3 } };
            resource.MergeFrom(new byte[] { 0xf8, 0x07, 0x09 });
            resource.ScopeSpans.Add(scope);
            var request = new ExportTraceServiceRequest();
            request.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(request.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync("/v1/traces", content)).EnsureSuccessStatusCode();
            using var result = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            var stored = ResourceSpans.Parser.ParseFrom(result.RootElement[0].GetProperty("rawPayload").GetBytesFromBase64());
            Assert.Equal("resource-schema", stored.SchemaUrl);
            Assert.Equal(3u, stored.Resource.DroppedAttributesCount);
            Assert.Equal("scope-schema", stored.ScopeSpans[0].SchemaUrl);
            Assert.Equal("scope-name", stored.ScopeSpans[0].Scope.Name);
            Assert.Equal("preserved", stored.ScopeSpans[0].Spans[0].Name);
            Assert.Equal(new byte[] { 0xf8, 0x07, 0x09 }, stored.ToByteArray().TakeLast(3));
            Assert.Equal(new byte[] { 0xf8, 0x07, 0x08 }, stored.ScopeSpans[0].ToByteArray().TakeLast(3));
            Assert.Equal(new byte[] { 0xf8, 0x07, 0x07 }, stored.ScopeSpans[0].Spans[0].ToByteArray().TakeLast(3));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task OversizedTraceDetailIsRejectedWithoutReturningAnUnboundedResponse()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await Send(client, Enumerable.Range(1, 51).Select(i => ((byte)i, "span", (ulong)i)).ToArray());
            using var response = await client.GetAsync("/traces/01000000000000000000000000000000/spans");
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task BatchWithExcessiveSharedContextExpansionIsRejectedAtomically()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var trace = new byte[16]; trace[0] = 1;
            var scope = new ScopeSpans();
            for (byte i = 1; i <= 12; i++)
            {
                var id = new byte[8]; id[0] = i;
                scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(trace), SpanId = ByteString.CopyFrom(id), Name = "span" });
            }
            var resource = new ResourceSpans { Resource = new() };
            resource.Resource.Attributes.Add(new OpenTelemetry.Proto.Common.V1.KeyValue
            {
                Key = "large", Value = new() { StringValue = new string('a', 900_000) }
            });
            resource.ScopeSpans.Add(scope);
            var batch = new ExportTraceServiceRequest();
            batch.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(batch.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            using var response = await client.PostAsync("/v1/traces", content);
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Equal("[]", await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task TraceDetailRejectsExcessivePayloadBytesEvenWithFewSpans()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var trace = new byte[16]; trace[0] = 1;
            var scope = new ScopeSpans();
            for (byte i = 1; i <= 6; i++)
            {
                var id = new byte[8]; id[0] = i;
                scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(trace), SpanId = ByteString.CopyFrom(id) });
            }
            var resource = new ResourceSpans { Resource = new() };
            resource.Resource.Attributes.Add(new OpenTelemetry.Proto.Common.V1.KeyValue
            {
                Key = "large", Value = new() { StringValue = new string('a', 750_000) }
            });
            resource.ScopeSpans.Add(scope);
            var batch = new ExportTraceServiceRequest();
            batch.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(batch.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync("/v1/traces", content)).EnsureSuccessStatusCode();
            using var response = await client.GetAsync("/traces/01000000000000000000000000000000/spans");
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task LargestAcceptedSpanCanBeInspectedAfterRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            var largeName = new string('\u0001', 3_900_000);
            using (var factory = CreateFactory(path))
                await Send(factory.CreateClient(), (1, largeName, 1));
            using var restarted = CreateFactory(path);
            using var response = await restarted.CreateClient().GetAsync("/traces/01000000000000000000000000000000/spans");
            response.EnsureSuccessStatusCode();
            using var result = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            var payload = ResourceSpans.Parser.ParseFrom(result.RootElement[0].GetProperty("rawPayload").GetBytesFromBase64());
            Assert.Equal(largeName, payload.ScopeSpans[0].Spans[0].Name);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task WriterReturnsPromptlyWhenSqliteWriteLockIsHeld()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await client.GetStringAsync("/traces/01000000000000000000000000000000/spans");
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var transaction = db.BeginTransaction();
            using var content = new ByteArrayContent(Array.Empty<byte>());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            var pending = client.PostAsync("/v1/traces", content);
            try
            {
                using var response = await pending.WaitAsync(TimeSpan.FromSeconds(6));
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }
            finally
            {
                transaction.Rollback();
                try { using var ignored = await pending.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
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
