"""Exercise the isolated CLI-managed telemetry pipeline with synthetic OTLP bursts."""
import concurrent.futures
import json
import os
import re
import socket
import sqlite3
import ssl
import subprocess
import tempfile
import threading
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DATA = Path(tempfile.mkdtemp(prefix="cylon-load-"))
(DATA / "telemetry").mkdir()


def free_port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


api_port, writer_port, receiver_port = [free_port() for _ in range(3)]
(DATA / "telemetry/config.json").write_text(json.dumps({"enabled": True, "receiverPort": receiver_port}))
environment = dict(os.environ, CYLON_HOME=str(DATA), CYLON_TEST_USER_CONTROL=str(DATA / "control"),
                   CYLON_API_PORT=str(api_port), CYLON_TELEMETRY_STORAGE_PORT=str(writer_port))
cli = ["dotnet", str(ROOT / "tests/HostOwnershipProbe/bin/Debug/net10.0/HostOwnershipProbe.dll")]


def command(*args):
    result = subprocess.run(cli + list(args), env=environment, capture_output=True, text=True, timeout=30)
    if result.returncode:
        raise RuntimeError(f"CLI {args}: {result.stderr} {result.stdout}")
    return result.stdout


def stored_count():
    with sqlite3.connect(f"file:{DATA}/telemetry/traces.sqlite?mode=ro", uri=True) as connection:
        return connection.execute("select count(*) from spans").fetchone()[0]


def storage_size():
    return sum(path.stat().st_size for path in (DATA / "telemetry").glob("traces.sqlite*"))


try:
    print(f"Data directory: {DATA}", flush=True)
    print(command("start"), flush=True)
    time.sleep(3)
    print(command("status"), flush=True)
    config = (DATA / "telemetry/collector.yaml").read_text()
    metrics_port = int(re.search(r"port: (\d+)\n  pipelines", config).group(1))
    tls = ssl.create_default_context(cafile=str(DATA / "telemetry/collector.crt"))

    def read_metrics():
        with urllib.request.urlopen(f"http://127.0.0.1:{metrics_port}/metrics", timeout=2) as response:
            lines = response.read().decode().splitlines()
        names = ("otelcol_exporter_queue_size", "otelcol_exporter_enqueue_failed_spans",
                 "otelcol_exporter_sent_spans", "otelcol_receiver_refused_spans")
        metrics = {line.split("{")[0].split(" ")[0]: float(line.rsplit(" ", 1)[-1])
                   for line in lines if line.startswith(names)}
        if "otelcol_exporter_queue_size" not in metrics:
            raise RuntimeError("Collector queue size metric is unavailable")
        return metrics

    print("initial", read_metrics(), stored_count(), storage_size(), flush=True)
    scenarios = [(1, 10, 64, 0), (4, 20, 512, 0), (12, 50, 2048, 0), (4, 20, 512, 0.1)]
    for scenario, (agent_count, spans_per_request, attribute_bytes, interval) in enumerate(scenarios):
        before_count, before_size = stored_count(), storage_size()
        queue_samples, sample_errors = [], []
        sampling_done = threading.Event()

        def sample_queue():
            while not sampling_done.is_set():
                try:
                    queue_samples.append(read_metrics()["otelcol_exporter_queue_size"])
                except Exception as error:
                    sample_errors.append(f"{type(error).__name__}: {error}")
                sampling_done.wait(0.05)

        sampler = threading.Thread(target=sample_queue)
        sampler.start()

        def send_agent(agent):
            accepted = 0
            errors = []
            for request_number in range(20):
                trace_id = f"{scenario + 1:02x}{agent + 1:02x}{request_number + 1:028x}"
                spans = [{"traceId": trace_id, "spanId": f"{index + 1:016x}", "name": "mock",
                          "startTimeUnixNano": "1760000000000000000", "endTimeUnixNano": "1760000000001000000",
                          "attributes": [{"key": "payload", "value": {"stringValue": "x" * attribute_bytes}}]}
                         for index in range(spans_per_request)]
                body = json.dumps({"resourceSpans": [{"resource": {"attributes": [{"key": "service.name",
                    "value": {"stringValue": "mock-agent"}}]}, "scopeSpans": [{"scope": {"name": "load-probe"},
                    "spans": spans}]}]}).encode()
                request = urllib.request.Request(f"https://127.0.0.1:{receiver_port}/v1/traces", body,
                                                 {"Content-Type": "application/json"})
                try:
                    with urllib.request.urlopen(request, context=tls, timeout=30) as response:
                        result = json.loads(response.read() or b"{}")
                    if result.get("partialSuccess"):
                        errors.append(f"partial success: {result}")
                    else:
                        accepted += 1
                except Exception as error:
                    errors.append(f"{type(error).__name__}: {error}")
                if interval and request_number < 19:
                    time.sleep(interval)
            return accepted, errors

        start = time.monotonic()
        try:
            with concurrent.futures.ThreadPoolExecutor(max_workers=agent_count) as pool:
                results = list(pool.map(send_agent, range(agent_count)))
            send_seconds = time.monotonic() - start
            accepted_spans = sum(result[0] for result in results) * spans_per_request
            deadline = time.monotonic() + 45
            while time.monotonic() < deadline and stored_count() - before_count < accepted_spans:
                time.sleep(0.2)
            drain_seconds = time.monotonic() - start
        finally:
            sampling_done.set()
            sampler.join()
        final_metrics = read_metrics()
        output = {"agents": agent_count, "spans_per_request": spans_per_request, "attribute_bytes": attribute_bytes,
                  "interval_seconds": interval, "requests": agent_count * 20,
                  "expected": agent_count * 20 * spans_per_request, "accepted_spans": accepted_spans,
                  "errors": [error for result in results for error in result[1]], "send_seconds": send_seconds,
                  "drain_seconds": drain_seconds, "stored": stored_count() - before_count,
                  "storage_before": before_size, "storage_after": storage_size(),
                  "max_queue": max(queue_samples) if queue_samples else None, "samples": len(queue_samples),
                  "sampling_errors": sample_errors, "metrics": final_metrics}
        print(json.dumps(output), flush=True)
        if sample_errors or not queue_samples:
            raise RuntimeError("Queue sampling failed; the sampled peak is incomplete")
    print("status", command("status"), flush=True)
finally:
    print("stop", command("stop"), flush=True)
