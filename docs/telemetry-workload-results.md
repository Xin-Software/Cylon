# Telemetry workload probe

This probe measures synthetic bursts through the CLI-managed Collector, TLS receiver, and SQLite writer.
It does not reproduce observed agent traffic.
The project has not agreed performance thresholds.
These results do not establish production capacity.

## Method

On 27 November 2026, commit `eae29ec` ran on Linux x86-64, Fedora kernel 7.3.4.
The machine had six Intel i5-8400 logical CPUs and 46 GiB RAM.
Other processes shared the machine.
The .NET SDK was 10.0.113.
The Collector was official v0.166.0.
`scripts/prepare-collector.sh` verified both release archive checksums.
Only the Linux executable ran.

Each mock agent sent 20 sequential OTLP JSON requests over HTTPS.
Agents ran concurrently without pacing or retries.
Each request held one trace and the listed number of unique spans.
Each span had one string attribute of the listed size.
The sender trusted the isolated host's generated certificate.
The probe sampled the Collector queue approximately every 50 ms.
It counted stored rows through a read-only SQLite connection after each burst.
It measured database, WAL, and shared-memory file sizes together.
The probes ran in sequence against one initially empty store.
The final count uses a maximum 45-second wait for accepted spans.

| Agents | Spans per trace | Attribute bytes | Sent spans | HTTP accepted | Stored | Sender time | Time to stored count | Sampled peak queue bytes | Storage increase bytes |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 10 | 64 | 200 | 200 | 200 | 0.072 s | 0.272 s | 28,640 | 107,152 |
| 4 | 20 | 512 | 1,600 | 1,600 | 1,600 | 0.134 s | 0.535 s | 201,144 | 1,977,920 |
| 12 | 50 | 2,048 | 12,000 | 9,800 | 9,800 | 0.461 s | 1.263 s | 16,689,728 | 44,110,488 |

HTTP accepted means requests returned success, multiplied by their span count.
The first two bursts stored all sent spans.
The last burst returned HTTP 503 for 44 requests containing 2,200 spans.
The Collector reported 2,200 enqueue failures and 2,200 receiver refusals.
These counters describe the same rejected spans and must not be added together.
CLI status reported 2,200 queue rejections, zero terminal export losses, and zero writer rejections.
The queue was empty after each burst.
The configured queue limit was 16,777,216 bytes.
The sampled peak can miss a higher instantaneous value.

Stored throughput through the count observation was approximately 734, 2,991, and 7,758 spans per second.
These figures include the polling interval and apply only to these short bursts.
Storage increases include SQLite allocation and WAL effects.
They are not estimates of permanent bytes per span.
The sender did not retry rejected requests.
The test does not cover a writer outage, long-running saturation, real trace distributions, or Windows execution.

## Reproduce

Run from the repository root with .NET 10 and Python 3 installed.
The script creates temporary data and control paths and selects loopback ports.
It starts and stops only its isolated host.
The port selection has a race with other local processes.

```sh
scripts/prepare-collector.sh
dotnet build tests/HostOwnershipProbe/HostOwnershipProbe.csproj
python3 docs/telemetry-workload-probe.py
```

The probe leaves its temporary data directory for inspection.
It reports its measurements as JSON and prints CLI status.
Review the host status and each response before interpreting the counts.
