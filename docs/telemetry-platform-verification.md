# Telemetry platform verification

These checks ran on Linux x64 on 28 November 2026 at commit `39c6da6`.
The host ran .NET SDK 10.0.113 and Linux kernel 7.3.4.
The tests used isolated temporary host data and loopback ports.
They did not use the existing Cylon host.

## Results

The preparation script downloaded the official OpenTelemetry Collector v0.166.0 archives.
It verified the pinned SHA-256 checksum for each archive before extraction.
The Release tool package contained both x64 Collector executables.
Their package bytes matched the verified extracted binaries.
The package also contained the API and telemetry service assemblies.
This check inspected one platform-independent NuGet package on Linux.
It did not install or run that package on Windows.

Five Linux CLI integration cases passed.
They covered repeated host commands, recovery after interruption, and API restart.
They covered Collector stop and restart without stopping the host or storage.
They sent JSON and protobuf OTLP traces over HTTPS with a mock sender.
The HTTPS cases also exercised certificate renewal and trace inspection.
These tests ran the built CLI and Collector from test output.
They did not exercise an installed Release package.

## Reproduce

To reproduce the historical results, check out commit `39c6da6` on Linux x64 with .NET 10.
Run these commands from that checkout.

```sh
scripts/prepare-collector.sh
mkdir -p /var/tmp/cylon-platform-pack /var/tmp/cylon-platform-test-tmp
dotnet pack src/Cylon.Cli -c Release -o /var/tmp/cylon-platform-pack
unzip -l /var/tmp/cylon-platform-pack/Cylon.Cli.0.35.0.nupkg | grep -E 'collector/(linux|windows)|api/Cylon.Api.dll|telemetry/Cylon.Telemetry.dll'
unzip -p /var/tmp/cylon-platform-pack/Cylon.Cli.0.35.0.nupkg tools/net10.0/any/collector/linux-amd64/otelcol | sha256sum
sha256sum src/Cylon.Cli/collector/linux-amd64/otelcol
unzip -p /var/tmp/cylon-platform-pack/Cylon.Cli.0.35.0.nupkg tools/net10.0/any/collector/windows-amd64/otelcol.exe | sha256sum
sha256sum src/Cylon.Cli/collector/windows-amd64/otelcol.exe
TMPDIR=/var/tmp/cylon-platform-test-tmp dotnet test tests/Cylon.Tests.Cli --filter 'FullyQualifiedName~Collector_accepts_traces_over_https|FullyQualifiedName~Collector_can_stop_and_restart_without_stopping_storage_or_the_host|FullyQualifiedName~Host_commands_repeat_and_recover_after_interruption_outside_git|FullyQualifiedName~Host_starts_the_api_without_a_repository_and_restarts_it_on_the_same_address'
```

Compare each package hash with the corresponding extracted binary hash.
Use a separate temporary directory and free loopback ports for the process tests.
The tests select their own ports and clean up their test hosts.

## Historical release gaps

These checks did not verify Windows lifecycle, Collector execution, certificate trust, or HTTPS ingestion.
Run the focused CLI tests on Windows x64 with the verified Collector artifacts before release.
Install the Release package on both platforms and repeat lifecycle and HTTPS checks.
Verify the package's Collector execution permissions on Linux after installation.
The checks do not establish compatibility with any particular agent harness.

For current archive verification, see [Build from source](repository-local-use.md#build-from-source).
