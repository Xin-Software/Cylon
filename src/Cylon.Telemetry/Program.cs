using System.Buffers.Binary;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

public class TelemetryProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4 * 1024 * 1024);
        var app = builder.Build();
        var path = builder.Configuration["Telemetry:DatabasePath"] ?? throw new InvalidOperationException("Telemetry:DatabasePath is required.");
        var store = new SpanStore(path);
        app.MapPost("/v1/traces", async (HttpRequest request) =>
        {
            if (request.ContentType != "application/x-protobuf") return Results.StatusCode(415);
            try
            {
                var rejected = await store.Write(request.Body, request.HttpContext.RequestAborted);
                var response = new ExportTraceServiceResponse();
                if (rejected > 0) response.PartialSuccess = new ExportTracePartialSuccess { RejectedSpans = rejected, ErrorMessage = "Invalid span identifiers." };
                return Results.Bytes(response.ToByteArray(), "application/x-protobuf");
            }
            catch (InvalidProtocolBufferException) { return Results.BadRequest(); }
            catch (RequestTooLargeException) { return Results.StatusCode(413); }
            catch (WriterBusyException) { return Results.StatusCode(503); }
            catch (OperationCanceledException) when (!request.HttpContext.RequestAborted.IsCancellationRequested) { return Results.StatusCode(503); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
        var responseGate = new SemaphoreSlim(1, 1);
        app.MapGet("/traces/{traceId}/spans", async (string traceId, HttpContext context) =>
        {
            if (traceId.Length != 32 || !traceId.All(Uri.IsHexDigit))
            {
                context.Response.StatusCode = 400;
                return;
            }
            if (!responseGate.Wait(0))
            {
                context.Response.StatusCode = 503;
                return;
            }
            try
            {
                var bytes = store.Read(Convert.FromHexString(traceId));
                context.Response.ContentType = "application/json";
                context.Response.ContentLength = bytes.Length;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await context.Response.Body.WriteAsync(bytes, timeout.Token);
            }
            catch (WriterBusyException) { context.Response.StatusCode = 503; }
            catch (QueryTooLargeException) { context.Response.StatusCode = 413; }
            catch (SqliteException) { context.Response.StatusCode = 503; }
            catch (OperationCanceledException) { context.Abort(); }
            finally { responseGate.Release(); }
        });
        app.Run();
    }
}

internal sealed class SpanStore
{
    private readonly string connectionString;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim queryGate = new(1, 1);

    public SpanStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS spans (
                trace_id BLOB NOT NULL, span_id BLOB NOT NULL, start_time BLOB NOT NULL,
                first_receipt INTEGER NOT NULL, payload BLOB NOT NULL,
                PRIMARY KEY (trace_id, span_id));
            CREATE INDEX IF NOT EXISTS spans_receipt ON spans(first_receipt);
            CREATE INDEX IF NOT EXISTS spans_start ON spans(start_time, trace_id, span_id);
            CREATE INDEX IF NOT EXISTS spans_trace_start ON spans(trace_id, start_time, span_id);
            """;
        command.ExecuteNonQuery();
    }

    public async Task<long> Write(Stream body, CancellationToken cancellationToken)
    {
        if (!gate.Wait(0)) throw new WriterBusyException();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var receipt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await body.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (memory.Length + count > 4 * 1024 * 1024) throw new RequestTooLargeException();
                memory.Write(buffer, 0, count);
            }
            var batch = ExportTraceServiceRequest.Parser.ParseFrom(memory.ToArray());
            timeout.Token.ThrowIfCancellationRequested();
            CheckExpandedSize(batch, timeout.Token);
            using var db = Open();
            using var transaction = db.BeginTransaction();
            long rejected = 0;
            foreach (var resource in batch.ResourceSpans)
            {
                var resourceTemplate = resource.Clone();
                resourceTemplate.ScopeSpans.Clear();
                foreach (var scope in resource.ScopeSpans)
                {
                    var scopeTemplate = scope.Clone();
                    scopeTemplate.Spans.Clear();
                    foreach (var span in scope.Spans)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (!Valid(span.TraceId, 16) || !Valid(span.SpanId, 8)) { rejected++; continue; }
                        var context = resourceTemplate.Clone();
                        var scopeCopy = scopeTemplate.Clone();
                        scopeCopy.Spans.Add(span.Clone());
                        context.ScopeSpans.Add(scopeCopy);
                        var start = new byte[8];
                        BinaryPrimitives.WriteUInt64BigEndian(start, span.StartTimeUnixNano);
                        using var command = db.CreateCommand();
                        command.Transaction = transaction;
                        command.CommandText = """
                            INSERT INTO spans(trace_id, span_id, start_time, first_receipt, payload)
                            VALUES ($trace, $span, $start, $receipt, $payload)
                            ON CONFLICT(trace_id, span_id) DO UPDATE SET start_time=excluded.start_time, payload=excluded.payload;
                            """;
                        command.Parameters.AddWithValue("$trace", span.TraceId.ToByteArray());
                        command.Parameters.AddWithValue("$span", span.SpanId.ToByteArray());
                        command.Parameters.AddWithValue("$start", start);
                        command.Parameters.AddWithValue("$receipt", receipt);
                        command.Parameters.AddWithValue("$payload", context.ToByteArray());
                        command.ExecuteNonQuery();
                    }
                }
            }
            timeout.Token.ThrowIfCancellationRequested();
            transaction.Commit();
            return rejected;
        }
        finally { gate.Release(); }
    }

    private static void CheckExpandedSize(ExportTraceServiceRequest batch, CancellationToken cancellationToken)
    {
        const long maxExpandedBytes = 8 * 1024 * 1024;
        long expanded = 0;
        foreach (var resource in batch.ResourceSpans)
        {
            long resourceBase = resource.CalculateSize();
            foreach (var scope in resource.ScopeSpans)
                resourceBase -= MessageSize(scope.CalculateSize());
            foreach (var scope in resource.ScopeSpans)
            {
                long scopeBase = scope.CalculateSize();
                foreach (var span in scope.Spans)
                    scopeBase -= MessageSize(span.CalculateSize());
                foreach (var span in scope.Spans)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Valid(span.TraceId, 16) || !Valid(span.SpanId, 8)) continue;
                    var singleScopeSize = checked((int)(scopeBase + MessageSize(span.CalculateSize())));
                    expanded += resourceBase + MessageSize(singleScopeSize);
                    if (expanded > maxExpandedBytes) throw new RequestTooLargeException();
                }
            }
        }
    }

    private static long MessageSize(int length) => 1L + CodedOutputStream.ComputeLengthSize(length) + length;

    public byte[] Read(byte[] traceId)
    {
        if (!queryGate.Wait(0)) throw new WriterBusyException();
        try
        {
            const int maxPayloadBytes = 4 * 1024 * 1024;
            const int maxResponseBytes = 32 * 1024 * 1024;
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT span_id, first_receipt, length(payload),
                    CASE WHEN length(payload) <= 4194304 THEN payload END
                FROM spans WHERE trace_id=$trace ORDER BY start_time, span_id LIMIT 51
                """;
            command.Parameters.AddWithValue("$trace", traceId);
            using var reader = command.ExecuteReader();
            using var output = new MemoryStream();
            output.WriteByte((byte)'[');
            var count = 0;
            long payloadBytes = 0;
            while (reader.Read())
            {
                if (++count > 50 || (payloadBytes += reader.GetInt64(2)) > maxPayloadBytes)
                    throw new QueryTooLargeException();
                var raw = (byte[])reader[3];
                var payload = ResourceSpans.Parser.ParseFrom(raw);
                var row = JsonSerializer.SerializeToUtf8Bytes(new { spanId = Convert.ToHexStringLower((byte[])reader[0]), firstReceipt = reader.GetInt64(1), payload = JsonSerializer.Deserialize<JsonElement>(JsonFormatter.Default.Format(payload)), rawPayload = raw });
                if (output.Length + row.Length + 2 > maxResponseBytes) throw new QueryTooLargeException();
                if (count > 1) output.WriteByte((byte)',');
                output.Write(row);
            }
            output.WriteByte((byte)']');
            return output.ToArray();
        }
        finally { queryGate.Release(); }
    }

    private static bool Valid(ByteString id, int size) => id.Length == size && id.Span.IndexOfAnyExcept((byte)0) >= 0;
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
}

internal sealed class RequestTooLargeException : Exception;

internal sealed class WriterBusyException : Exception;

internal sealed class QueryTooLargeException : Exception;
