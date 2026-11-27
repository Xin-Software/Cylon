# Telemetry storage design

This design covers the storage interface in revision 16 of the central host and trace collection plan.
The storage process owns the global trace store, including ingestion, queries, purge, and retention.
The Collector and API communicate with this process through loopback HTTP.
The host manages the processes using its existing [ownership model](host-ownership.md).

## Run the storage service

The CLI bundles the storage process.
The host stores traces at `telemetry/traces.sqlite` under its data directory.
The storage process listens on IPv4 loopback port 5281.
Set `CYLON_TELEMETRY_STORAGE_PORT` before host startup to select a different port.

The host defaults to inspection mode.
An API query starts storage and holds it open until the query finishes.
Set `CYLON_TELEMETRY_ENABLED=true` before host startup to keep storage running and accept writer requests.
A storage failure leaves the core API available.

Run `cylon status` to see the storage state and most recent failure.
Run `cylon service stop telemetry-storage` to stop storage and suspend automatic startup.
Run `cylon service restart telemetry-storage` to restore automatic startup.
With collection disabled, the next trace query starts storage.

## Collector handoff

Use the official Collector with the OTLP HTTP receiver, memory limiter, and OTLP HTTP exporter.
Configure only a trace pipeline.
The public receiver accepts JSON and protobuf over HTTPS.
Use a separate stable IPv4 loopback endpoint for the writer.
The Collector exports binary protobuf to the writer at `POST /v1/traces`.
The storage process limits request body size.
The exporter uses uncompressed protobuf on that connection. [Collector OTLP HTTP exporter](https://github.com/open-telemetry/opentelemetry-collector/blob/main/exporter/otlphttpexporter/README.md)

Enable the exporter's in-memory sending queue.
Enable batching on that queue.
Set a byte budget for queued data.
Set a separate batch limit.
Reserve memory for one in-flight batch, decoding, serialization, and SQLite writes.
A queue byte budget measures serialized data and only accounts for part of the process memory.
Reject queue overflow promptly.
Set finite export timeouts.
Set finite retry windows.
Start with one export consumer to bound concurrent writer calls.
Size the request limit to fit the configured batch and the largest allowed span with its context.
Tune the queue, batch, body, and timeout limits together during the workload benchmark.
Check the bundled Collector configuration on both release platforms.
Check the queue sizing on both release platforms. [Collector exporter helper](https://github.com/open-telemetry/opentelemetry-collector/blob/main/exporter/exporterhelper/README.md)

The writer returns a successful OTLP response after its SQLite transaction commits.
Collector acceptance only confirms acceptance into the pipeline.
A writer outage can consume queue capacity while the host restarts the writer.
Use HTTP 503 for temporary storage failure.
Use HTTP 429 while the hard storage limit rejects ingestion.
Reject an invalid request with HTTP 400.
For a request with valid and invalid spans, commit the valid rows.
After commit, return OTLP partial success with the rejected span count.
Collector retries can repeat a batch after a lost response.
A retry can replace a row because latest receipt determines the stored value.
A Collector crash or forced stop can discard queued or in-flight spans.
Report known rejections, terminal export failures, and queue overflow with separate counts to avoid counting retries as lost spans.
Keep received data out of diagnostic messages. [OTLP specification](https://opentelemetry.io/docs/specs/otlp/)

## Process lifecycle

The host starts the writer before it starts the Collector.
Writer readiness requires a listening endpoint and an initialized database.
The host can start storage in inspection mode while collection is disabled.
That mode serves reads, purge, and due retention work.
It rejects ingestion with HTTP 503.
The host stops the Collector first on shutdown or disable.
Allow the Collector a bounded interval to flush.
Then refuse new writer ingestion.
Allow a bounded interval for the active transaction to finish.
Report drain timeouts.
Start storage on demand for queries, purge, or cleanup when collection is disabled.
Coordinate these requests through one host lifecycle operation.
Share a writer start across concurrent requests.
Keep the writer running until the last operation finishes.
Make the idle stop decision under the same lifecycle coordination.
A request that arrives during stop waits for that stop before it restarts storage.
The API reports a storage failure on the telemetry page and keeps other routes available.

## Stored span

Keep the database and its sidecar files in the central telemetry data directory.
Reuse the repository's SQLite provider and write-ahead logging pattern.
Use one mutation path for ingest batches, purge, and retention.
Use short read transactions so queries can run during writes.

Each row has one 16-byte trace ID and one 8-byte span ID as its composite primary key.
Require each ID to be nonzero.
Store start time, first receipt time, and a protobuf BLOB with the complete span and its context.
Encode unsigned nanosecond start times as fixed-width big-endian BLOBs for exact ordering.
Store UTC first receipt time as an integer.
Index first receipt time for retention.
Index the start time and IDs for trace listing.
Use the composite primary key to find spans for a selected trace.

Construct the payload as an OTLP `ResourceSpans` containing one `ScopeSpans` with one `Span`.
Copy the resource, instrumentation scope, their schema URLs, and the entire span.
Keep resource and scope presence, attributes, events, links, status, dropped counts, and value types.
Copy protobuf unknown fields that reach the writer.
The Collector decodes incoming OTLP.
It re-encodes OTLP for export.
The writer receives the re-encoded packet and preserves the fields it contains.
The writer stores known fields as received, independent of harness-specific conventions.
The full protobuf payload is authoritative.
The scalar columns are lookup and retention metadata. [OTLP trace schema](https://github.com/open-telemetry/opentelemetry-proto/blob/main/opentelemetry/proto/trace/v1/trace.proto)

For each accepted request, upsert valid rows in one transaction.
Set receipt time when the writer accepts the request for processing.
Replace the entire payload and start time on a primary key conflict.
Keep the original first receipt time.
Process repeated keys in request order.
The later write wins within a batch.
Serialize accepted batches so the order of writes matches the writer's receipt order.
A late span with a new span ID joins its trace even when earlier spans already exist.
After expiry or purge removes a row, subsequent receipt creates a new row.

## Query interface

The API uses these private storage operations.
Use JSON for query results.
Forward telemetry through explicit API routes.
Require no project context.
Use lower-case hex for IDs.
Use decimal strings for nanosecond timestamps.
Use OTLP JSON value encoding for stored span details to preserve types and integer precision in the browser.

The public routes are `GET /api/telemetry/traces` and `GET /api/telemetry/traces/{traceId}/spans`.
Both return an `items` array and a `nextCursor` value.
Detail rows include the OTLP JSON payload and its original protobuf as base64 `rawPayload`.
The raw payload preserves protobuf fields that OTLP JSON cannot represent.
The managed API asks the host to keep storage available while each query runs.
For a standalone API, set `Cylon:Telemetry:StorageEndpoint` to the writer's loopback HTTP origin.
The API returns HTTP 503 when the configured storage service is unavailable.

| Operation | Request and result |
| --- | --- |
| `GET /traces` | Accept optional `traceId`, inclusive `startFrom`, exclusive `startBefore`, `pageSize`, and `cursor`. Return trace ID, latest matching span start time, matching span count, and optional next cursor. |
| `GET /traces/{traceId}/spans` | Accept the same time and pagination fields. Return each matched span with its IDs and full OTLP payload. Return an empty list when no spans match. |
| `GET /health` | Return readiness, ingest state, known writer rejections, storage consumption, and the latest storage error. The host also tracks Collector failures. |
| `DELETE /traces` | Remove all retained spans in a transaction. Report success after commit. Return an error if the purge fails. Collector buffers may repopulate the store. |

Trace listing filters spans before it groups them by trace ID.
It sorts groups by latest matching span start time descending, then trace ID ascending.
Trace detail sorts matching spans by start time ascending, then span ID ascending.
Parent IDs let the UI assemble the available hierarchy from retrieved pages.
Show a span with a missing parent at the top level.
Apply the list time window to detail requests from that list.

Use keyset pagination.
Set the default page size to 50 rows.
Set the maximum page size to 200 rows.
Fetch one additional row to decide whether to return a next cursor.
Bind each cursor to the operation, normalized filters, and last sort tuple.
Apply the cursor after grouping for trace lists.
For these lists, continue at an earlier latest start time or above the last trace ID at equal time.
Return HTTP 400 for malformed IDs, times, or limits.
Return HTTP 400 for mismatched cursors.
Apply the row limit to each detail page.
Apply a payload byte limit to each detail page.
Return at least one accepted span per nonempty page.
Build the cursor from the last returned row when the byte limit shortens the page.
Set the detail response budget to accommodate the largest accepted span and its OTLP JSON representation.

Each page sees a consistent SQLite read snapshot.
New or replaced spans can move traces between pages while a user reads.
Refresh starts a new listing from the first page.
Each page can use its own snapshot.
The interface can omit an exact global count.

## Retention scheduling

Set `CYLON_TELEMETRY_RETENTION_DAYS` to a positive number to change the 30-day retention period.
Set `CYLON_TELEMETRY_CLEANUP_SECONDS` to a value from 1 through 86400 to change the one-hour cleanup interval.
Set these values before host startup.

The host requests cleanup at startup to remove spans that expired during downtime.
This runs independently of API readiness.
The host requests cleanup periodically while it runs.
The same schedule applies when collection is disabled.
The host starts storage in inspection mode if scheduled cleanup needs it.
The host coalesces cleanup requests while a cleanup is pending or running.
On failure, the host reports the storage error.
The host retries after a delay.

The host calls the private `POST /retention/cleanup` operation.
The writer runs cleanup through its single mutation path.
The operation completes after the cleanup transaction finishes.
It applies the retention policy using first receipt time.
Cleanup can run alongside queries.
The host counts cleanup as an active storage operation until it finishes.
Set `CYLON_TELEMETRY_SOFT_LIMIT_BYTES` and `CYLON_TELEMETRY_HARD_LIMIT_BYTES` before host startup.
The defaults are 10,000,000,000 and 15,000,000,000 bytes.
The soft limit must be positive and lower than the hard limit.
The writer measures the database, WAL, and shared-memory file sizes.
It also checks projected database allocation before committing a batch.
SQLite can add WAL pages during commit, so a batch can exceed the hard limit.
The writer rejects later batches until cleanup reduces storage below the soft limit.
The writer persists that rejection state across restarts.
The writer reports rejected span counts and degraded status.
Cleanup removes the oldest spans in batches when allocation reaches the soft limit.
Each batch removes at most 1,000 spans and at most one tenth of retained spans.
Cleanup checks allocation after each batch.
It vacuums the database and truncates its WAL to reclaim space.
A reader can delay the WAL checkpoint and cause cleanup to fail.
The host reports that failure and retries cleanup.
A limit below the empty database size prevents cleanup from reaching the target.
Budget behavior and temporary disk use still require representative workload measurements.

## Verification

A temporary Linux component probe passed with SQLite 3.54.1 and OpenTelemetry protobuf definitions 1.45.2.
The probe used generated OTLP messages and the proposed row and cursor model.
It checked full span, resource, and scope values after reopening the database.
It also checked replacement, first receipt preservation, late arrival, time filtering, and pagination at equal timestamps.

Run the [SQLite and OTLP design probe](telemetry-storage-probe.py) from the repository root.
The probe creates a temporary SQLite database.
It exercises the proposed schema and queries with generated Python OTLP messages.

```sh
cylon_probe_dir=$(mktemp -d)
python3 -m venv "$cylon_probe_dir/venv"
"$cylon_probe_dir/venv/bin/python" -m pip install opentelemetry-proto==1.45.2 protobuf==7.36.2
"$cylon_probe_dir/venv/bin/python" docs/telemetry-storage-probe.py
```

The output begins with `PASS` when the probe assertions succeed.

Implementation checks must exercise the live Collector and writer on the chosen release builds.
Use a mock sender to verify HTTPS with JSON and protobuf.
Check queue overflow.
Check temporary writer failure.
Check duplicate delivery.
Check bounded shutdown.
Check storage inspection with collection disabled.
Check purge with collection disabled.
Check cleanup at startup with collection disabled.
Check periodic cleanup with collection disabled.
Check that the writer stays available to a query that overlaps cleanup.
Measure query behavior with representative data.
Measure write behavior with representative data.
Measure size accounting with representative data.
Measure disk reclamation with representative data.
Collector execution, TLS, Windows, and benchmark checks remain open.
