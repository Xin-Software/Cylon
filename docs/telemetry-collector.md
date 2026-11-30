# Local trace collection

Cylon disables trace collection by default.
Create `telemetry/config.json` under the Cylon data directory to enable it.

```json
{"enabled": true, "receiverPort": 4318}
```

Run `cylon service restart telemetry-storage` after you change this file.
This restarts the telemetry services without restarting the host.
If the new collection settings are invalid, Cylon reports the error and disables capture.
You can still inspect and purge stored traces.
Correct the settings and restart the telemetry services to enable capture again.
Run `cylon service stop collector` to stop only the Collector.
Run `cylon service restart collector` to start it again.
Run `cylon service stop telemetry-writer` to stop only the writer.
Run `cylon service restart telemetry-writer` to start it again.
The Collector can buffer traces while the writer is stopped.
The receiver accepts OTLP HTTP JSON and protobuf at `https://127.0.0.1:4318/v1/traces`.
Change `receiverPort` to select another loopback port.
Configure each sender separately to export traces.

Cylon creates `telemetry/collector.crt` and `telemetry/collector.key` when collection starts.
Set the sender's OTLP TLS certificate setting to the full path of `collector.crt`.
Keep the private key private.
Cylon renews the certificate within 30 days of expiry and restarts the Collector.
Update sender trust after renewal.
Check `cylon status` for telemetry failures.
Status retains the most recent Collector and writer failures separately.

# Release preparation

CLI tests prepare the Collector automatically on Linux and Windows x64.
They download the pinned archive and verify its checksum before extraction.
The shared cache is under the user's local application data directory in `Cylon/collector`.
Set `CYLON_COLLECTOR_ARCHIVES` to use another archive directory, including an offline cache.
Remove a corrupt cached archive before retrying.

The standalone build runs `scripts/prepare-collector.sh` for the selected runtime.
The script downloads the official Collector v0.166.0 archive for that runtime.
It verifies the upstream SHA-256 digests before it extracts the executables.
The build requires disk space for the executable and the release archive.
Set `CYLON_COLLECTOR_ARCHIVES` to a directory containing the verified archives for an offline build.
Each release archive includes its platform-specific Collector executable.
The release artifacts and checksums are published in the [official release](https://github.com/open-telemetry/opentelemetry-collector-releases/releases/tag/v0.166.0).

The status command reports queue rejections, terminal export losses, and writer rejections separately.
These counts cover the current host session.
A process crash can prevent the host from observing a final count.
Writer rejections count invalid spans after the valid spans commit.
