# Agent tracing (experimental)

Agent tracing is experimental.
Collection is off by default.
Traces can be incomplete or change as we develop this feature.

Cylon bundles the Collector for Linux x64, Linux ARM64, and Windows x64.
Packaging verifies the Collector archive against the pinned upstream SHA-256 digest before extraction.

Cylon can receive OpenTelemetry traces from local senders.
Enable collection in `telemetry/config.json` under the Cylon data directory:

```json
{"enabled": true, "receiverPort": 4318}
```

Restart the telemetry services after you change the file:

```sh
cylon service restart telemetry-storage
```

Cylon creates a TLS certificate when collection starts.
Configure each sender to trust `<Cylon data directory>/telemetry/collector.crt`.

Run `cylon status` to check telemetry errors.
Collection failures do not stop the Cylon API.

Use `cylon service stop collector` to stop trace collection.
Use `cylon service restart collector` to start it again.
