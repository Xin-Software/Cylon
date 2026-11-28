# Telemetry recovery evidence

These checks ran on Linux x64 on 28 November 2026 at commit `7b739ff`.
They used isolated host data and loopback ports.
The focused process checks used fixtures under `/var/tmp/cylon-recovery-fixtures`.
The Collector preparation script verified the pinned Linux and Windows archive checksums.
Only the Linux Collector ran in these checks.

## Observations

Six CLI process integration checks passed.
They killed the host, API, Collector, and writer in isolated hosts.
The host restarted the API on its original address after an unexpected exit.
The status reported the API failure and the host remained unchanged.
The host restarted the Collector and writer after their unexpected exits.
The status retained both telemetry failure reports.
The project API remained available during writer failure and with collection disabled.
A mock sender sent a span over TLS while the writer was stopped.
The span appeared through the telemetry API after the writer restarted.
A separate check filled the bounded Collector queue while the writer was paused.
The Collector rejected a batch and reported queue rejection.
After the writer was killed and restarted, the API returned buffered spans.
This check does not establish lossless delivery for every accepted span.

The startup cleanup check removed an expired span after a host restart.
The periodic cleanup check removed expired spans while collection was disabled.
Work items and retrospective records remained available after cleanup.
The 25 writer and telemetry query API checks also passed.
They cover persistence, expiry, size limits, degraded ingestion, and recovery after cleanup.

## Reproduction

Prepare the Collector archives with `scripts/prepare-collector.sh`.
Run the writer and query checks with:

```sh
dotnet test tests/Cylon.Tests.Api --filter 'FullyQualifiedName~TelemetryWriterTests|FullyQualifiedName~TelemetryQueryApiTests'
```

Run the process checks with:

```sh
mkdir -p /var/tmp/cylon-recovery-fixtures
TMPDIR=/var/tmp/cylon-recovery-fixtures dotnet test tests/Cylon.Tests.Cli --filter 'FullyQualifiedName~Collector_buffers_batches_during_writer_failure_and_reports_a_full_queue|FullyQualifiedName~Collector_can_stop_and_restart_without_stopping_storage_or_the_host|FullyQualifiedName~Startup_cleanup_expires_spans_without_waiting_for_periodic_cleanup|FullyQualifiedName~Retention_runs_with_collection_disabled_and_preserves_work_and_retrospectives|FullyQualifiedName~Host_starts_the_api_without_a_repository_and_restarts_it_on_the_same_address|FullyQualifiedName~Host_commands_repeat_and_recover_after_interruption_outside_git'
```

## Evidence gaps

Windows process behavior was not tested.
The tests use a mock sender, not an agent harness.
The process checks establish bounded rejection, not a throughput or loss guarantee.
The browser was not exercised in this recovery run.
See `telemetry-workload-results.md` for separate synthetic workload observations.
