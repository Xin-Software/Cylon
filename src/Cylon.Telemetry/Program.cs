using System.Buffers.Binary;
using System.Text.Json;
using System.Globalization;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.Net.Http.Headers;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Trace.V1;

public class TelemetryProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4 * 1024 * 1024);
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));
        var app = builder.Build();
        var path = builder.Configuration["Telemetry:DatabasePath"] ?? throw new InvalidOperationException("Telemetry:DatabasePath is required.");
        var retentionDaysText = builder.Configuration["Telemetry:RetentionDays"] ?? "30";
        if (!double.TryParse(retentionDaysText, NumberStyles.Float, CultureInfo.InvariantCulture, out var retentionDays)
            || !double.IsFinite(retentionDays) || retentionDays <= 0 || retentionDays > 365000)
            throw new InvalidOperationException("Telemetry:RetentionDays must be a positive number no greater than 365000.");
        var softText = builder.Configuration["Telemetry:SoftLimitBytes"] ?? "10000000000";
        var hardText = builder.Configuration["Telemetry:HardLimitBytes"] ?? "15000000000";
        if (!long.TryParse(softText, NumberStyles.None, CultureInfo.InvariantCulture, out var softLimit)
            || !long.TryParse(hardText, NumberStyles.None, CultureInfo.InvariantCulture, out var hardLimit)
            || softLimit <= 0 || hardLimit <= softLimit)
            throw new InvalidOperationException("Telemetry storage limits must be positive, and the soft limit must be below the hard limit.");
        var store = new SpanStore(path, softLimit, hardLimit);
        var retention = TimeSpan.FromDays(retentionDays);
        var inspectionOnly = builder.Configuration.GetValue<bool>("Telemetry:InspectionOnly");
        var readyProof = builder.Configuration["Telemetry:HostReadyProof"];
        app.MapGet("/health", (HttpContext context) =>
        {
            if (readyProof is not null)
                context.Response.Headers["X-Cylon-Telemetry-Ready"] = readyProof;
            return Results.Ok(new { ready = true, ingestionEnabled = !inspectionOnly, rejectedSpans = store.RejectedSpans, degraded = store.Degraded, storageBytes = store.StorageBytes });
        });
        app.MapPost("/v1/traces", async (HttpRequest request) =>
        {
            if (inspectionOnly || app.Lifetime.ApplicationStopping.IsCancellationRequested) return Results.StatusCode(503);
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
                || !contentType.MediaType.Equals("application/x-protobuf", StringComparison.OrdinalIgnoreCase))
                return Results.StatusCode(415);
            try
            {
                var rejected = await store.Write(request.Body, request.HttpContext.RequestAborted);
                var response = new ExportTraceServiceResponse();
                if (rejected > 0) response.PartialSuccess = new ExportTracePartialSuccess { RejectedSpans = rejected, ErrorMessage = "Invalid span identifiers or telemetry storage limit reached." };
                return Results.Bytes(response.ToByteArray(), "application/x-protobuf");
            }
            catch (InvalidProtocolBufferException) { return Results.BadRequest(); }
            catch (RequestTooLargeException) { return Results.StatusCode(413); }
            catch (WriterBusyException) { return Results.StatusCode(503); }
            catch (OperationCanceledException) when (!request.HttpContext.RequestAborted.IsCancellationRequested) { return Results.StatusCode(503); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
        app.MapPost("/retention/cleanup", async (HttpContext context) =>
        {
            try
            {
                await store.Cleanup(DateTimeOffset.UtcNow.Subtract(retention).ToUnixTimeMilliseconds(), context.RequestAborted);
                return Results.Ok();
            }
            catch (WriterBusyException) { return Results.StatusCode(503); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
        var responseGate = new SemaphoreSlim(1, 1);
        async Task Query(HttpContext context, string? traceId, bool detail)
        {
            if (!QueryOptions.TryParse(context.Request.Query, traceId, detail, out var options))
            {
                context.Response.StatusCode = 400;
                return;
            }
            if (!responseGate.Wait(0)) { context.Response.StatusCode = 503; return; }
            try
            {
                var bytes = store.Query(options!);
                context.Response.ContentType = "application/json";
                context.Response.ContentLength = bytes.Length;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await context.Response.Body.WriteAsync(bytes, timeout.Token);
            }
            catch (WriterBusyException) { context.Response.StatusCode = 503; }
            catch (SqliteException) { context.Response.StatusCode = 503; }
            catch (OperationCanceledException) { context.Abort(); }
            finally { responseGate.Release(); }
        }
        app.MapDelete("/traces", async (HttpContext context) =>
        {
            try { await store.Purge(context.RequestAborted); return Results.NoContent(); }
            catch (WriterBusyException) { return Results.StatusCode(503); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
        app.MapGet("/traces", (HttpContext context) => Query(context, null, false));
        app.MapGet("/traces/{traceId}/spans", (string traceId, HttpContext context) => Query(context, traceId, true));
        if (readyProof is not null)
            _ = Task.Run(() =>
            {
                // The host holds this pipe open. EOF also covers unexpected host exit.
                Console.In.Read();
                app.Lifetime.StopApplication();
            });
        app.Run();
    }
}

internal sealed class SpanStore
{
    private long rejectedSpans;
    public long RejectedSpans => Interlocked.Read(ref rejectedSpans);
    private readonly string connectionString;
    private readonly long softLimit;
    private readonly long hardLimit;
    private readonly string databasePath;
    private int degraded;
    public long StorageBytes => FileSize(databasePath) + FileSize(databasePath + "-wal") + FileSize(databasePath + "-shm");
    public bool Degraded => Volatile.Read(ref degraded) != 0;
    // Only one sender can wait for retention cleanup. Other senders and purges fail fast.
    private readonly SemaphoreSlim requestGate = new(1, 1);
    private readonly SemaphoreSlim storageGate = new(1, 1);
    private readonly SemaphoreSlim queryGate = new(1, 1);

    public SpanStore(string path, long softLimit, long hardLimit)
    {
        databasePath = Path.GetFullPath(path);
        this.softLimit = softLimit;
        this.hardLimit = hardLimit;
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
        using var state = db.CreateCommand();
        state.CommandText = "PRAGMA user_version";
        if (Convert.ToInt64(state.ExecuteScalar(), CultureInfo.InvariantCulture) == 1 || StorageBytes >= hardLimit)
            SetDegraded(db, true);
    }

    private async Task EnterWriter(TimeSpan cleanupWait, CancellationToken cancellationToken)
    {
        if (!requestGate.Wait(0)) throw new WriterBusyException();
        try
        {
            if (!await storageGate.WaitAsync(cleanupWait, cancellationToken))
                throw new WriterBusyException();
        }
        catch
        {
            requestGate.Release();
            throw;
        }
    }

    private void ExitWriter()
    {
        storageGate.Release();
        requestGate.Release();
    }

    public async Task Purge(CancellationToken cancellationToken)
    {
        await EnterWriter(TimeSpan.Zero, cancellationToken);
        try
        {
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = "DELETE FROM spans";
            command.ExecuteNonQuery();
            Reclaim(db);
            ResumeIfBelowSoft(db);
        }
        finally { ExitWriter(); }
    }

    public async Task<long> Write(Stream body, CancellationToken cancellationToken)
    {
        await EnterWriter(TimeSpan.FromSeconds(1), cancellationToken);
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
            if (StorageBytes >= hardLimit) SetDegraded(db, true);
            if (Degraded)
            {
                var countRejected = batch.ResourceSpans.Sum(r => r.ScopeSpans.Sum(s => (long)s.Spans.Count));
                Interlocked.Add(ref rejectedSpans, countRejected);
                return countRejected;
            }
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
            using var projected = db.CreateCommand();
            projected.Transaction = transaction;
            projected.CommandText = "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()";
            var allocated = Convert.ToInt64(projected.ExecuteScalar(), CultureInfo.InvariantCulture);
            var projectedBytes = Math.Max(allocated, FileSize(databasePath)) + FileSize(databasePath + "-wal") + FileSize(databasePath + "-shm");
            if (projectedBytes >= hardLimit)
            {
                transaction.Rollback();
                SetDegraded(db, true);
                var rejectedBatch = batch.ResourceSpans.Sum(r => r.ScopeSpans.Sum(s => (long)s.Spans.Count));
                Interlocked.Add(ref rejectedSpans, rejectedBatch);
                return rejectedBatch;
            }
            transaction.Commit();
            if (StorageBytes >= hardLimit) SetDegraded(db, true);
            Interlocked.Add(ref rejectedSpans, rejected);
            return rejected;
        }
        finally { ExitWriter(); }
    }

    public async Task Cleanup(long cutoff, CancellationToken cancellationToken)
    {
        if (!storageGate.Wait(0)) throw new WriterBusyException();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var db = Open();
            using var transaction = db.BeginTransaction();
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM spans WHERE first_receipt <= $cutoff";
            command.Parameters.AddWithValue("$cutoff", cutoff);
            command.ExecuteNonQuery();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            Reclaim(db);
            while (StorageBytes >= softLimit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var oldest = db.CreateCommand();
                oldest.CommandText = """
                    DELETE FROM spans WHERE rowid IN (
                        SELECT rowid FROM spans ORDER BY first_receipt, rowid
                        LIMIT (SELECT MIN(1000, MAX(1, COUNT(*) / 10)) FROM spans));
                    """;
                if (oldest.ExecuteNonQuery() == 0) break;
                Reclaim(db);
            }
            ResumeIfBelowSoft(db);
        }
        finally { storageGate.Release(); }
        await Task.CompletedTask;
    }

    private static long FileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (FileNotFoundException) { return 0; }
    }

    private void SetDegraded(SqliteConnection db, bool value)
    {
        using var command = db.CreateCommand();
        command.CommandText = value ? "PRAGMA user_version=1" : "PRAGMA user_version=0";
        command.ExecuteNonQuery();
        Volatile.Write(ref degraded, value ? 1 : 0);
    }

    private void ResumeIfBelowSoft(SqliteConnection db)
    {
        if (StorageBytes >= softLimit || !Degraded) return;
        SetDegraded(db, false);
        try
        {
            Checkpoint(db);
            if (StorageBytes >= softLimit) SetDegraded(db, true);
        }
        catch
        {
            SetDegraded(db, true);
            throw;
        }
    }

    private void Checkpoint(SqliteConnection db)
    {
        if (!queryGate.Wait(TimeSpan.FromSeconds(5))) throw new WriterBusyException();
        try
        {
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            using var checkpoint = command.ExecuteReader();
            if (!checkpoint.Read() || checkpoint.GetInt32(0) != 0) throw new WriterBusyException();
        }
        finally { queryGate.Release(); }
    }

    private void Reclaim(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = "VACUUM";
        command.ExecuteNonQuery();
        Checkpoint(db);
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

    public byte[] Query(QueryOptions options)
    {
        if (!queryGate.Wait(TimeSpan.FromSeconds(5))) throw new WriterBusyException();
        try
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: true);
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            var where = " WHERE 1=1";
            if (options.TraceId is not null) { where += " AND trace_id=$trace"; command.Parameters.AddWithValue("$trace", Convert.FromHexString(options.TraceId)); }
            if (options.From is not null) { where += " AND start_time >= $from"; command.Parameters.AddWithValue("$from", TimeBytes(options.From.Value)); }
            if (options.Before is not null) { where += " AND start_time < $before"; command.Parameters.AddWithValue("$before", TimeBytes(options.Before.Value)); }
            if (options.Detail)
            {
                if (options.LastTime is not null) { where += " AND (start_time > $last OR (start_time = $last AND span_id > $id))"; }
                command.CommandText = "SELECT start_time, span_id, first_receipt, payload FROM spans" + where + " ORDER BY start_time, span_id LIMIT $limit";
            }
            else
            {
                command.CommandText = "SELECT MAX(start_time) AS latest, trace_id, COUNT(*) FROM spans" + where + " GROUP BY trace_id";
                if (options.LastTime is not null) command.CommandText += " HAVING latest < $last OR (latest = $last AND trace_id > $id)";
                command.CommandText += " ORDER BY latest DESC, trace_id LIMIT $limit";
            }
            if (options.LastTime is not null)
            {
                command.Parameters.AddWithValue("$last", TimeBytes(options.LastTime.Value));
                command.Parameters.AddWithValue("$id", Convert.FromHexString(options.LastId!));
            }
            command.Parameters.AddWithValue("$limit", options.PageSize + 1);
            using var reader = command.ExecuteReader();
            var rows = new List<byte[]>();
            ulong lastTime = 0;
            string? lastId = null;
            var more = false;
            var bytes = 0;
            while (reader.Read())
            {
                if (rows.Count == options.PageSize) { more = true; break; }
                var time = BinaryPrimitives.ReadUInt64BigEndian((byte[])reader[0]);
                var id = Convert.ToHexStringLower((byte[])reader[1]);
                byte[] row;
                if (options.Detail)
                {
                    var raw = (byte[])reader[3];
                    var payload = ResourceSpans.Parser.ParseFrom(raw);
                    row = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        traceId = options.TraceId,
                        spanId = id,
                        startTime = time.ToString(CultureInfo.InvariantCulture),
                        firstReceipt = reader.GetInt64(2),
                        payload = OtlpTraceJson.Format(payload),
                        rawPayload = raw
                    }, OtlpTraceJson.SerializationOptions);
                    if (rows.Count > 0 && bytes + row.Length > 32 * 1024 * 1024) { more = true; break; }
                }
                else row = JsonSerializer.SerializeToUtf8Bytes(new { traceId = id, latestStartTime = time.ToString(CultureInfo.InvariantCulture), matchingSpanCount = reader.GetInt64(2) });
                rows.Add(row);
                bytes += row.Length;
                lastTime = time;
                lastId = id;
            }
            using var output = new MemoryStream();
            output.Write("{\"items\":["u8);
            for (var i = 0; i < rows.Count; i++) { if (i > 0) output.WriteByte((byte)','); output.Write(rows[i]); }
            output.Write("],\"nextCursor\":"u8);
            output.Write(JsonSerializer.SerializeToUtf8Bytes(more ? options.Cursor(lastTime, lastId!) : null));
            output.WriteByte((byte)'}');
            return output.ToArray();
        }
        finally { queryGate.Release(); }
    }

    private static byte[] TimeBytes(ulong time)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, time);
        return bytes;
    }

    private static bool Valid(ByteString id, int size) => id.Length == size && id.Span.IndexOfAnyExcept((byte)0) >= 0;
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
}

internal sealed class RequestTooLargeException : Exception;

internal sealed class WriterBusyException : Exception;


internal sealed record QueryOptions(bool Detail, string? TraceId, ulong? From, ulong? Before, int PageSize, ulong? LastTime, string? LastId)
{
    private sealed record CursorData(bool Detail, string? TraceId, ulong? From, ulong? Before, ulong Time, string Id);
    public string Cursor(ulong time, string id) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CursorData(Detail, TraceId, From, Before, time, id))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryParse(IQueryCollection query, string? routeTrace, bool detail, out QueryOptions? options)
    {
        options = null;
        foreach (var key in new[] { "traceId", "startFrom", "startBefore", "pageSize", "cursor" })
            if (query.TryGetValue(key, out var values) && values.Count != 1) return false;
        var trace = detail ? routeTrace : query["traceId"].FirstOrDefault();
        if (detail && query.ContainsKey("traceId")) return false;
        if (trace is not null && (!ValidId(trace, 32))) return false;
        trace = trace?.ToLowerInvariant();
        if (!ParseTime(query["startFrom"].FirstOrDefault(), out var from) || !ParseTime(query["startBefore"].FirstOrDefault(), out var before)) return false;
        var pageSize = 50;
        if (query.ContainsKey("pageSize") && (!int.TryParse(query["pageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize) || pageSize < 1 || pageSize > 200)) return false;
        ulong? lastTime = null;
        string? lastId = null;
        if (query.TryGetValue("cursor", out var cursor))
        {
            try
            {
                if (cursor.ToString().Length > 1024) return false;
                var encoded = cursor.ToString().Replace('-', '+').Replace('_', '/');
                encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
                var data = JsonSerializer.Deserialize<CursorData>(Convert.FromBase64String(encoded));
                if (data is null || data.Detail != detail || data.TraceId != trace || data.From != from || data.Before != before || !ValidId(data.Id, detail ? 16 : 32)) return false;
                lastTime = data.Time; lastId = data.Id;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return false; }
        }
        options = new(detail, trace, from, before, pageSize, lastTime, lastId);
        return true;
    }
    private static bool ValidId(string? value, int length) => value is not null && value.Length == length && value.All(Uri.IsHexDigit) && value.Any(c => c != '0');
    private static bool ParseTime(string? value, out ulong? result)
    {
        result = null;
        if (value is null) return true;
        if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) return false;
        result = parsed;
        return true;
    }
}
