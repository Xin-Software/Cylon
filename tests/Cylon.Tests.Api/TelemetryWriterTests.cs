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
    public async Task CleanupAllowsQueriesAndDefersOneIngestionUntilItFinishes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await Send(client, (1, "available", 1));
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var transaction = db.BeginTransaction();
            var cleanup = Task.Run(() => client.PostAsync("/retention/cleanup", null));
            Task ingestion;
            try
            {
                await Task.Delay(150);
                Assert.False(cleanup.IsCompleted, "Cleanup must still wait for the write lock.");
                using var concurrent = await client.PostAsync("/retention/cleanup", null).WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, concurrent.StatusCode);
                using var response = await client.GetAsync("/traces/01000000000000000000000000000000/spans").WaitAsync(TimeSpan.FromSeconds(2));
                response.EnsureSuccessStatusCode();
                Assert.Contains("available", await response.Content.ReadAsStringAsync());
                Assert.False(cleanup.IsCompleted, "The query must finish before cleanup resumes.");

                var first = Send(client, (2, "deferred", 2));
                var second = Send(client, (3, "deferred", 3));
                var busy = await Task.WhenAny(first, second).WaitAsync(TimeSpan.FromSeconds(2));
                var error = await Assert.ThrowsAsync<HttpRequestException>(() => busy);
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, error.StatusCode);
                ingestion = busy == first ? second : first;
                Assert.False(ingestion.IsCompleted, "One ingestion should wait for cleanup.");
            }
            finally { transaction.Rollback(); }
            using var result = await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
            result.EnsureSuccessStatusCode();
            await ingestion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("deferred", await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task PurgeReportsBusyWriterAndPreservesTracesUntilRetry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await Send(client, (1, "retained", 20));
            using var slow = new SlowStream();
            var ingestion = factory.Server.SendAsync(context =>
            {
                context.Request.Method = "POST";
                context.Request.Path = "/v1/traces";
                context.Request.ContentType = "application/x-protobuf";
                context.Request.Body = slow;
            });
            await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                using var failed = await client.DeleteAsync("/traces");
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, failed.StatusCode);
                Assert.Contains("retained", await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            }
            finally { slow.Release.TrySetResult(); }
            Assert.Equal(200, (await ingestion).Response.StatusCode);
            (await client.DeleteAsync("/traces")).EnsureSuccessStatusCode();
            await Send(client, (2, "buffered", 30));
            var detail = await client.GetStringAsync("/traces/01000000000000000000000000000000/spans");
            Assert.DoesNotContain("retained", detail);
            Assert.Contains("buffered", detail);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task PurgeRemovesAllTracesAndAllowsLaterIngestion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await Send(client, (1, "before", 20));
            (await client.DeleteAsync("/traces")).EnsureSuccessStatusCode();
            using var empty = JsonDocument.Parse(await client.GetStringAsync("/traces"));
            Assert.Equal(0, empty.RootElement.GetProperty("items").GetArrayLength());
            await Send(client, (2, "after", 30));
            Assert.Contains("after", await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task HealthReportsInvalidSpansRejectedAfterCommit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var batch = new ExportTraceServiceRequest();
            var resource = new ResourceSpans();
            var scope = new ScopeSpans();
            scope.Spans.Add(new Span { Name = "invalid" });
            scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), SpanId = ByteString.CopyFrom(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }), Name = "valid" });
            resource.ScopeSpans.Add(scope);
            batch.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(batch.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            using var response = await client.PostAsync("/v1/traces", content);
            response.EnsureSuccessStatusCode();
            Assert.Equal(1, ExportTraceServiceResponse.Parser.ParseFrom(await response.Content.ReadAsByteArrayAsync()).PartialSuccess.RejectedSpans);
            using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.Equal(1, health.RootElement.GetProperty("rejectedSpans").GetInt64());
            Assert.Contains("valid", await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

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
            using var restarted = CreateFactory(path, inspectionOnly: true);
            using var reader = restarted.CreateClient();
            var result = await reader.GetStringAsync("/traces/01000000000000000000000000000000/spans");
            Assert.Contains("first", result);
            using var packet = new ByteArrayContent([]);
            packet.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            using var rejected = await reader.PostAsync("/v1/traces", packet);
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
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
            var receipt = before.RootElement.GetProperty("items")[0].GetProperty("firstReceipt").GetInt64();
            await Task.Delay(20);
            await Send(client, (1, "intermediate", 25), (1, "replacement", 30), (2, "late", 10));
            var after = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Equal(2, after.RootElement.GetProperty("items").GetArrayLength());
            Assert.Contains("late", after.RootElement.GetProperty("items")[0].GetRawText());
            Assert.Contains("replacement", after.RootElement.GetProperty("items")[1].GetRawText());
            Assert.DoesNotContain("original", after.RootElement.GetProperty("items")[1].GetRawText());
            Assert.Equal(receipt, after.RootElement.GetProperty("items")[1].GetProperty("firstReceipt").GetInt64());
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

    [Fact]
    public async Task TraceListFiltersBeforeGroupingAndPaginatesEqualTimes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var batch = new ExportTraceServiceRequest();
            var resource = new ResourceSpans();
            var scope = new ScopeSpans();
            foreach (var (trace, id, time) in new[] { (1, 1, 5UL), (1, 2, 10UL), (2, 1, 10UL), (3, 1, 20UL) })
            {
                var traceId = new byte[16]; traceId[0] = (byte)trace;
                var spanId = new byte[8]; spanId[0] = (byte)id;
                scope.Spans.Add(new Span
                {
                    TraceId = ByteString.CopyFrom(traceId),
                    SpanId = ByteString.CopyFrom(spanId),
                    StartTimeUnixNano = time,
                    ParentSpanId = ByteString.CopyFrom(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0 }),
                    Kind = Span.Types.SpanKind.Server,
                    Links = { new Span.Types.Link { TraceId = ByteString.CopyFrom(traceId), SpanId = ByteString.CopyFrom(spanId) } }
                });
            }
            resource.ScopeSpans.Add(scope);
            batch.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(batch.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync("/v1/traces", content)).EnsureSuccessStatusCode();
            using var first = JsonDocument.Parse(await client.GetStringAsync("/traces?startFrom=10&startBefore=20&pageSize=1"));
            var row = first.RootElement.GetProperty("items")[0];
            Assert.Equal("01000000000000000000000000000000", row.GetProperty("traceId").GetString());
            Assert.Equal("10", row.GetProperty("latestStartTime").GetString());
            Assert.Equal(1, row.GetProperty("matchingSpanCount").GetInt32());
            var cursor = Uri.EscapeDataString(first.RootElement.GetProperty("nextCursor").GetString()!);
            using var second = JsonDocument.Parse(await client.GetStringAsync($"/traces?startFrom=10&startBefore=20&pageSize=1&cursor={cursor}"));
            Assert.Equal("02000000000000000000000000000000", second.RootElement.GetProperty("items")[0].GetProperty("traceId").GetString());
            Assert.Equal(JsonValueKind.Null, second.RootElement.GetProperty("nextCursor").ValueKind);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.GetAsync($"/traces?startFrom=11&startBefore=20&cursor={cursor}")).StatusCode);
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans?startFrom=10&startBefore=20"));
            Assert.Single(detail.RootElement.GetProperty("items").EnumerateArray());
            var span = detail.RootElement.GetProperty("items")[0].GetProperty("payload")
                .GetProperty("scopeSpans")[0].GetProperty("spans")[0];
            Assert.Equal("01000000000000000000000000000000", span.GetProperty("traceId").GetString());
            Assert.Equal("0900000000000000", span.GetProperty("parentSpanId").GetString());
            Assert.Equal("0200000000000000", span.GetProperty("links")[0].GetProperty("spanId").GetString());
            Assert.Equal(2, span.GetProperty("kind").GetInt32());
            foreach (var query in new[] { "traceId=abc", "startFrom=-1", "startBefore=18446744073709551616", "pageSize=0", "pageSize=201", "cursor=bad" })
                Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.GetAsync("/traces?" + query)).StatusCode);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task CleanupExpiresOriginalReceiptButKeepsLaterSpan()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, retentionDays: "0.00001");
            using var client = factory.CreateClient();
            await Send(client, (1, "original", 1));
            await Task.Delay(1000);
            await Send(client, (1, "retry", 1), (2, "late", 2));
            using var cleanup = await client.PostAsync("/retention/cleanup", null);
            cleanup.EnsureSuccessStatusCode();
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Single(detail.RootElement.GetProperty("items").EnumerateArray());
            Assert.Contains("late", detail.RootElement.GetRawText());
            using var list = JsonDocument.Parse(await client.GetStringAsync("/traces"));
            Assert.Single(list.RootElement.GetProperty("items").EnumerateArray());
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task HardLimitRejectsUntilCleanupFallsBelowSoftLimit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, softLimit: "81920", hardLimit: "100000");
            using var client = factory.CreateClient();
            await Send(client, (1, new string('a', 40000), 1));
            using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.True(health.RootElement.GetProperty("degraded").GetBoolean());
            await Send(client, (3, "rejected", 3));
            using var rejectedHealth = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.Equal(1, rejectedHealth.RootElement.GetProperty("rejectedSpans").GetInt64());
            using var cleanup = await client.PostAsync("/retention/cleanup", null);
            cleanup.EnsureSuccessStatusCode();
            using var after = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.False(after.RootElement.GetProperty("degraded").GetBoolean());
            Assert.True(after.RootElement.GetProperty("storageBytes").GetInt64() < 81920);
            await Send(client, (2, "resumed", 2));
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Contains("resumed", detail.RootElement.GetRawText());
            Assert.DoesNotContain("rejected", detail.RootElement.GetRawText());
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task SizeCleanupRemovesOldestSpansAndReclaimsDatabaseSpace()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, softLimit: "86016", hardLimit: "200000");
            using var client = factory.CreateClient();
            await Send(client, (1, new string('a', 22000), 1));
            await Task.Delay(10);
            await Send(client, (2, new string('b', 22000), 2));
            var before = new FileInfo(path).Length;
            using var cleanup = await client.PostAsync("/retention/cleanup", null);
            cleanup.EnsureSuccessStatusCode();
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            var spans = detail.RootElement.GetProperty("items");
            Assert.Single(spans.EnumerateArray());
            Assert.Equal("0200000000000000", spans[0].GetProperty("spanId").GetString());
            Assert.True(new FileInfo(path).Length < before);
            Assert.True(new FileInfo(path).Length < 86016);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task SizeCleanupRemovesAnOldestPrefixAcrossMultipleBatches()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, softLimit: "98304", hardLimit: "1048576");
            using var client = factory.CreateClient();
            for (byte id = 1; id <= 20; id++)
            {
                await Send(client, (id, new string('x', 4000), id));
                await Task.Delay(2);
            }
            using var cleanup = await client.PostAsync("/retention/cleanup", null);
            cleanup.EnsureSuccessStatusCode();
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            var ids = detail.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => Convert.ToByte(item.GetProperty("spanId").GetString()![..2], 16)).ToArray();
            Assert.InRange(ids.Length, 1, 19);
            Assert.Equal(Enumerable.Range(21 - ids.Length, ids.Length).Select(id => (byte)id), ids);
            using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.True(health.RootElement.GetProperty("storageBytes").GetInt64() < 98304);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task HardLimitRejectionRemainsDegradedAcrossRestartUntilCleanup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var factory = CreateFactory(path, softLimit: "81920", hardLimit: "200000"))
            using (var client = factory.CreateClient())
                await Send(client, (1, new string('a', 60000), 1));
            using (var factory = CreateFactory(path, softLimit: "81920", hardLimit: "100000"))
            using (var client = factory.CreateClient())
            {
                await Send(client, (2, "rejected", 2));
                using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
                Assert.True(health.RootElement.GetProperty("degraded").GetBoolean());
                Assert.InRange(health.RootElement.GetProperty("storageBytes").GetInt64(), 81920, 199999);
            }
            using (var factory = CreateFactory(path, softLimit: "81920", hardLimit: "200000"))
            using (var client = factory.CreateClient())
            {
                await Send(client, (3, "still rejected", 3));
                using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
                Assert.True(health.RootElement.GetProperty("degraded").GetBoolean());
                Assert.Equal(1, health.RootElement.GetProperty("rejectedSpans").GetInt64());
                using var cleanup = await client.PostAsync("/retention/cleanup", null);
                cleanup.EnsureSuccessStatusCode();
                await Send(client, (4, "resumed", 4));
                using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
                Assert.Contains("resumed", detail.RootElement.GetRawText());
                Assert.DoesNotContain("still rejected", detail.RootElement.GetRawText());
            }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task HealthCountsLiveWalPinnedByReader()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, softLimit: "1048576", hardLimit: "2097152");
            using var client = factory.CreateClient();
            await Send(client, (1, "initial", 1));
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var transaction = db.BeginTransaction(deferred: true);
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT count(*) FROM spans";
            command.ExecuteScalar();
            for (byte i = 2; i <= 12; i++) await Send(client, (i, new string('a', 8000), i));
            var physical = new FileInfo(path).Length + new FileInfo(path + "-wal").Length;
            using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.True(health.RootElement.GetProperty("storageBytes").GetInt64() >= physical);
            transaction.Rollback();
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task PinnedWalBlocksRecoveryUntilReaderReleasesIt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path, softLimit: "100000", hardLimit: "160000");
            using var client = factory.CreateClient();
            await Send(client, (1, "initial", 1));
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var transaction = db.BeginTransaction(deferred: true);
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT count(*) FROM spans";
            command.ExecuteScalar();
            for (byte id = 2; id <= 30; id++)
            {
                await Send(client, (id, new string('x', 6000), id));
                using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
                if (health.RootElement.GetProperty("degraded").GetBoolean()) break;
            }
            using var blocked = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.True(blocked.RootElement.GetProperty("degraded").GetBoolean());
            Assert.True(blocked.RootElement.GetProperty("rejectedSpans").GetInt64() > 0);
            using var failed = await client.PostAsync("/retention/cleanup", null);
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            transaction.Rollback();
            using var cleanup = await client.PostAsync("/retention/cleanup", null);
            cleanup.EnsureSuccessStatusCode();
            using var recovered = JsonDocument.Parse(await client.GetStringAsync("/health"));
            Assert.False(recovered.RootElement.GetProperty("degraded").GetBoolean());
            Assert.True(recovered.RootElement.GetProperty("storageBytes").GetInt64() < 100000);
            await Send(client, (31, "resumed", 31));
            using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Contains("resumed", detail.RootElement.GetRawText());
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task RestartKeepsHardLimitRejectionAfterPinnedWalShrinks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-budget-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var factory = CreateFactory(path, softLimit: "81920", hardLimit: "200000"))
            using (var client = factory.CreateClient())
            {
                await Send(client, (1, new string('a', 60000), 1));
                using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    db.Open();
                    using var transaction = db.BeginTransaction(deferred: true);
                    using var command = db.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "SELECT count(*) FROM spans";
                    command.ExecuteScalar();
                    for (byte id = 2; id <= 30; id++)
                    {
                        await Send(client, (id, new string('x', 6000), id));
                        using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
                        if (health.RootElement.GetProperty("degraded").GetBoolean()) break;
                    }
                    using var rejected = JsonDocument.Parse(await client.GetStringAsync("/health"));
                    Assert.True(rejected.RootElement.GetProperty("degraded").GetBoolean());
                    Assert.True(rejected.RootElement.GetProperty("rejectedSpans").GetInt64() > 0);
                    transaction.Rollback();
                }
                using var shrunk = JsonDocument.Parse(await client.GetStringAsync("/health"));
                Assert.InRange(shrunk.RootElement.GetProperty("storageBytes").GetInt64(), 81920, 199999);
            }
            using (var factory = CreateFactory(path, softLimit: "81920", hardLimit: "200000"))
            using (var client = factory.CreateClient())
            {
                await Send(client, (31, "rejected after restart", 31));
                using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
                Assert.True(health.RootElement.GetProperty("degraded").GetBoolean());
                Assert.Equal(1, health.RootElement.GetProperty("rejectedSpans").GetInt64());
                using var cleanup = await client.PostAsync("/retention/cleanup", null);
                cleanup.EnsureSuccessStatusCode();
                await Send(client, (32, "resumed", 32));
                using var detail = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
                Assert.Contains("resumed", detail.RootElement.GetRawText());
                Assert.DoesNotContain("rejected after restart", detail.RootElement.GetRawText());
            }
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
            var stored = ResourceSpans.Parser.ParseFrom(result.RootElement.GetProperty("items")[0].GetProperty("rawPayload").GetBytesFromBase64());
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
    public async Task TraceDetailPaginatesWithoutLosingSpans()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            await Send(client, Enumerable.Range(1, 51).Select(i => ((byte)i, "span", (ulong)i)).ToArray());
            using var response = await client.GetAsync("/traces/01000000000000000000000000000000/spans");
            response.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            Assert.Equal(50, page.RootElement.GetProperty("items").GetArrayLength());
            var cursor = page.RootElement.GetProperty("nextCursor").GetString();
            using var next = JsonDocument.Parse(await client.GetStringAsync($"/traces/01000000000000000000000000000000/spans?cursor={Uri.EscapeDataString(cursor!)}"));
            Assert.Single(next.RootElement.GetProperty("items").EnumerateArray());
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
            using var empty = JsonDocument.Parse(await client.GetStringAsync("/traces/01000000000000000000000000000000/spans"));
            Assert.Empty(empty.RootElement.GetProperty("items").EnumerateArray());
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task TraceDetailSplitsPagesAtPayloadLimit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            using var client = factory.CreateClient();
            var trace = new byte[16]; trace[0] = 1;
            var scope = new ScopeSpans();
            for (byte i = 1; i <= 8; i++)
            {
                var id = new byte[8]; id[0] = i;
                scope.Spans.Add(new Span { TraceId = ByteString.CopyFrom(trace), SpanId = ByteString.CopyFrom(id) });
            }
            var resource = new ResourceSpans { Resource = new() };
            resource.Resource.Attributes.Add(new OpenTelemetry.Proto.Common.V1.KeyValue
            {
                Key = "large", Value = new() { StringValue = new string('\u0001', 750_000) }
            });
            resource.ScopeSpans.Add(scope);
            var batch = new ExportTraceServiceRequest();
            batch.ResourceSpans.Add(resource);
            using var content = new ByteArrayContent(batch.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync("/v1/traces", content)).EnsureSuccessStatusCode();
            using var response = await client.GetAsync("/traces/01000000000000000000000000000000/spans");
            response.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            Assert.InRange(page.RootElement.GetProperty("items").GetArrayLength(), 1, 7);
            var cursor = Uri.EscapeDataString(page.RootElement.GetProperty("nextCursor").GetString()!);
            using var next = JsonDocument.Parse(await client.GetStringAsync($"/traces/01000000000000000000000000000000/spans?cursor={cursor}"));
            Assert.Equal(8, page.RootElement.GetProperty("items").GetArrayLength() + next.RootElement.GetProperty("items").GetArrayLength());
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
            var payload = ResourceSpans.Parser.ParseFrom(result.RootElement.GetProperty("items")[0].GetProperty("rawPayload").GetBytesFromBase64());
            Assert.Equal(largeName, payload.ScopeSpans[0].Spans[0].Name);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task TraceIngestionAcceptsProtobufContentTypeRegardlessOfCaseOrParameters()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            foreach (var contentType in new[] { "APPLICATION/X-PROTOBUF", "application/x-protobuf; charset=utf-8" })
            {
                var response = await factory.Server.SendAsync(context =>
                {
                    context.Request.Method = "POST";
                    context.Request.Path = "/v1/traces";
                    context.Request.ContentType = contentType;
                    context.Request.Body = new MemoryStream(Array.Empty<byte>());
                });
                Assert.Equal(200, response.Response.StatusCode);
            }
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }

    [Fact]
    public async Task TraceIngestionRejectsNonProtobufMissingOrMalformedContentType()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cylon-telemetry-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var factory = CreateFactory(path);
            foreach (var contentType in new string?[] { "application/json", null, "not a media type" })
            {
                var response = await factory.Server.SendAsync(context =>
                {
                    context.Request.Method = "POST";
                    context.Request.Path = "/v1/traces";
                    if (contentType is not null) context.Request.ContentType = contentType;
                    context.Request.Body = new MemoryStream(Array.Empty<byte>());
                });
                Assert.Equal(415, response.Response.StatusCode);
            }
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

    private static WebApplicationFactory<TelemetryProgram> CreateFactory(string path, bool inspectionOnly = false, string? retentionDays = null, string? softLimit = null, string? hardLimit = null) =>
        new WebApplicationFactory<TelemetryProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Telemetry:DatabasePath", path);
            builder.UseSetting("Telemetry:InspectionOnly", inspectionOnly.ToString());
            if (retentionDays is not null) builder.UseSetting("Telemetry:RetentionDays", retentionDays);
            if (softLimit is not null) builder.UseSetting("Telemetry:SoftLimitBytes", softLimit);
            if (hardLimit is not null) builder.UseSetting("Telemetry:HardLimitBytes", hardLimit);
        });
}
