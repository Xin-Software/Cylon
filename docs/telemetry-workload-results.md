# Telemetry workload probe

This probe measures synthetic workloads through the CLI-managed Collector, TLS receiver, and SQLite writer.
The project has not agreed performance thresholds.
These results do not establish production capacity or representative agent workloads.

## Workload evidence and gap

The repository contains no measured harness trace distribution for this workload.
The [OpenAI Agents API tracing guide](https://developers.openai.com/api/docs/guides/agents-api/tracing) describes agent, generation, and tool spans.
It shows an illustrative trace with three agents, eleven generation spans, and ten tool spans.
That example is not a frequency or size distribution.
Its API export path does not establish the local CLI sender's behavior.
It supports investigating concurrent agents and multiple spans, but not selecting typical rates or sizes.

The cases below vary concurrency, trace size, attribute size, and pacing to exercise the pipeline.
Their values are test choices, not measured agent traffic.
The paced case waits 100 ms between completed requests per sender.
The burst cases send each next request immediately.
To establish representative ranges, collect authorized local harness traces across agreed tasks and concurrency levels.
Measure active agent counts, export intervals, spans per request, serialized sizes, and burst distributions.
Agree coverage and performance thresholds after inspecting those observations.

## Method

On 27 November 2026, commit `eae29ec` ran on Linux x86-64, Fedora kernel 7.3.4.
The machine had six Intel i5-8400 logical CPUs and 46 GiB RAM.
Other processes shared the machine.
The .NET SDK was 10.0.113.
The Collector was official v0.166.0.
`scripts/prepare-collector.sh` verified both release archive checksums.
Only the Linux executable ran.

Each mock agent sent 20 sequential OTLP JSON requests over HTTPS.
Agents ran concurrently without retries.
Each request held one trace and the listed number of unique spans.
Each span had one string attribute of the listed size.
The sender trusted the isolated host's generated certificate.
The probe sampled the Collector queue approximately every 50 ms.
It counted stored rows through a read-only SQLite connection after each workload.
It measured database, WAL, and shared-memory file sizes together.
The workloads ran in sequence against one initially empty store.
The probe waited at most 45 seconds for accepted spans to appear.

| Agents | Spans per trace | Attribute bytes | Wait between requests | Sent spans | HTTP accepted | Stored | Sender time | Time to stored count | Sampled peak queue bytes | Storage change bytes |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 10 | 64 | 0 s | 200 | 200 | 200 | 0.075 s | 0.276 s | 28,640 | 107,152 |
| 4 | 20 | 512 | 0 s | 1,600 | 1,600 | 1,600 | 0.150 s | 0.551 s | 236,640 | 2,168,112 |
| 12 | 50 | 2,048 | 0 s | 12,000 | 10,150 | 10,150 | 0.413 s | 1.417 s | 16,689,728 | 45,624,160 |
| 4 | 20 | 512 | 0.1 s | 1,600 | 1,600 | 1,600 | 2.004 s | 2.204 s | 94,656 | -1,231,048 |

HTTP accepted means successful requests without partial success, multiplied by their span count.
The first, second, and fourth workloads stored all sent spans.
The third workload returned HTTP 503 for 37 requests containing 1,850 spans.
The Collector reported 1,850 enqueue failures and 1,850 receiver refusals.
These counters describe the same rejected spans and must not be added together.
CLI status reported 1,850 queue rejections, zero terminal export losses, and zero writer rejections.
The queue was empty after each workload.
The configured queue limit was 16,777,216 bytes.
The sampled peak can miss a higher instantaneous value.
Every sampling attempt succeeded in this run.
The probe reports unavailable samples and exits with an error when sampling fails.
An injected sampling failure produced a null peak, recorded errors, and a nonzero exit.

Stored throughput through the count observation was approximately 725, 2,903, 7,164, and 726 spans per second.
These figures include the polling interval and apply only to these short workloads.
Storage changes include SQLite allocation and WAL effects.
The final decrease shows that file allocation can shrink between observations.
These changes are not estimates of permanent bytes per span.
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

The probe prints and retains its temporary data directory for inspection.
It reports measurements as JSON and prints CLI status.
Review the host status and each response before interpreting the counts.
