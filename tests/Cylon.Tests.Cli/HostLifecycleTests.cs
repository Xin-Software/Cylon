using System.Net.Http.Json;
using System.Text.Json;
using Cylon.Cli;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkItemRetrospectives;
using Cylon.Infrastructure.Knowledge;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Cylon.Tests.Cli;

public class HostLifecycleTests
{
    [Theory]
    [InlineData("1", 1)]
    [InlineData("5280", 5280)]
    [InlineData(" 65535\n", 65535)]
    public void TryParsePort_accepts_valid_ports(string text, int expected)
    {
        Assert.True(HostLifecycle.TryParsePort(text, out var port));
        Assert.Equal(expected, port);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+5280")]
    [InlineData("65536")]
    [InlineData("9999999999999")]
    [InlineData("abc")]
    public void TryParsePort_rejects_invalid_ports(string? text)
    {
        Assert.False(HostLifecycle.TryParsePort(text, out _));
    }

    [Fact]
    public async Task Startup_cleanup_expires_spans_without_waiting_for_periodic_cleanup()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-startup-retention-").FullName;
        static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var apiPort = FreePort();
        var writerPort = FreePort();
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: true, retentionDays: "0.00001", cleanupSeconds: "86400");
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var tracePath = "/api/telemetry/traces/01000000000000000000000000000000/spans";
            (await client.GetAsync(tracePath, timeout.Token)).EnsureSuccessStatusCode();
            using var packet = new ByteArrayContent(Convert.FromHexString("0A26122412220A1001000000000000000000000000000000120801000000000000002A0474657374"));
            packet.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync($"http://127.0.0.1:{writerPort}/v1/traces", packet, timeout.Token)).EnsureSuccessStatusCode();
            Assert.Contains("test", await client.GetStringAsync(tracePath, timeout.Token));
            await Run(directory, "stop");
            await Task.Delay(1200, timeout.Token);
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: false, retentionDays: "0.00001", cleanupSeconds: "86400");
            while ((await client.GetStringAsync(tracePath, timeout.Token)).Contains("test")) await Task.Delay(100, timeout.Token);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Collector_buffers_batches_during_writer_failure_and_reports_a_full_queue()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-collector-queue-").FullName;
        static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var receiverPort = FreePort();
        var writerPort = FreePort();
        var apiPort = FreePort();
        var telemetry = Path.Combine(directory, "data", "telemetry");
        Directory.CreateDirectory(telemetry);
        await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), $"{{\"enabled\":true,\"receiverPort\":{receiverPort}}}");
        Process? writer = null;
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var client = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null &&
                    certificate.GetCertHashString() == System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Path.Combine(telemetry, "collector.crt")).GetCertHashString()
            });
            using var storage = new HttpClient();
            while (true)
            {
                try { (await storage.GetAsync($"http://127.0.0.1:{writerPort}/health", timeout.Token)).EnsureSuccessStatusCode(); break; }
                catch (HttpRequestException) { await Task.Delay(100, timeout.Token); }
            }
            var database = Path.Combine(telemetry, "traces.sqlite");
            var writerPid = Directory.EnumerateDirectories("/proc")
                .Select(Path.GetFileName).Where(name => int.TryParse(name, out _))
                .Select(name => (name, path: $"/proc/{name}/environ"))
                .Where(entry => { try { return File.ReadAllText(entry.path).Contains($"Telemetry__DatabasePath={database}\0", StringComparison.Ordinal); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } })
                .Select(entry => int.Parse(entry.name!)).Single();
            writer = Process.GetProcessById(writerPid);
            using (var stop = Process.Start("kill", $"-STOP {writerPid}")!) { await stop.WaitForExitAsync(timeout.Token); Assert.Equal(0, stop.ExitCode); }
            using var apiClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            Assert.Equal(HttpStatusCode.OK, (await apiClient.GetAsync("/api/projects", timeout.Token)).StatusCode);

            var padding = new string('x', 256 * 1024);
            var accepted = 0;
            var rejected = false;
            for (var i = 1; i <= 160; i++)
            {
                var payload = $"{{\"resourceSpans\":[{{\"scopeSpans\":[{{\"spans\":[{{\"traceId\":\"01000000000000000000000000000000\",\"spanId\":\"{i:x16}\",\"name\":\"{padding}\"}}]}}]}}]}}";
                using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                using var response = await client.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces", content, timeout.Token);
                if (response.IsSuccessStatusCode) accepted++;
                else if (response.StatusCode == HttpStatusCode.ServiceUnavailable) { rejected = true; break; }
                else Assert.Fail($"Unexpected Collector status: {response.StatusCode}");
            }
            Assert.True(accepted >= 32, $"Expected at least 32 accepted batches before rejection, but received {accepted}.");
            Assert.True(rejected, "The Collector must reject a batch when its queue fills.");
            while (true)
            {
                var status = await Run(directory, "status");
                var count = System.Text.RegularExpressions.Regex.Match(status, @"Collector queue rejected: (\d+) spans");
                if (count.Success && long.Parse(count.Groups[1].Value) > 0) break;
                await Task.Delay(100, timeout.Token);
            }

            writer.Kill();
            await writer.WaitForExitAsync(timeout.Token);
            while (true)
            {
                try
                {
                    var detail = await apiClient.GetStringAsync("/api/telemetry/traces/01000000000000000000000000000000/spans", timeout.Token);
                    if (detail.Contains("0000000000000001", StringComparison.Ordinal) && detail.Contains("0000000000000002", StringComparison.Ordinal)) break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(250, timeout.Token);
            }
        }
        finally
        {
            if (writer is { HasExited: false }) writer.Kill();
            writer?.Dispose();
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Collector_accepts_traces_over_https(bool protobuf)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-collector-https-").FullName;
        using var ports = new TcpListener(IPAddress.Loopback, 0);
        ports.Start();
        var receiverPort = ((IPEndPoint)ports.LocalEndpoint).Port;
        ports.Stop();
        using var writer = new TcpListener(IPAddress.Loopback, 0);
        writer.Start();
        var writerPort = ((IPEndPoint)writer.LocalEndpoint).Port;
        writer.Stop();
        using var api = new TcpListener(IPAddress.Loopback, 0);
        api.Start();
        var apiPort = ((IPEndPoint)api.LocalEndpoint).Port;
        api.Stop();
        var telemetry = Path.Combine(directory, "data", "telemetry");
        Directory.CreateDirectory(telemetry);
        await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), $"{{\"enabled\":true,\"receiverPort\":{receiverPort}}}");
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            await WaitForCollector(directory);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var handler = new HttpClientHandler();
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && certificate.GetCertHashString() ==
                    System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Path.Combine(telemetry, "collector.crt")).GetCertHashString();
            using var client = new HttpClient(handler);
            var payload = "{\"resourceSpans\":[{\"scopeSpans\":[{\"spans\":[{\"traceId\":\"01000000000000000000000000000000\",\"spanId\":\"0100000000000000\",\"name\":\"https-json\"}]}]}]}";
            while (true)
            {
                try
                {
                    using HttpContent content = protobuf
                        ? new ByteArrayContent(Convert.FromHexString("0A26122412220A1001000000000000000000000000000000120801000000000000002A0474657374"))
                        : new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                    if (protobuf) content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
                    using var response = await client.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces", content, timeout.Token);
                    response.EnsureSuccessStatusCode();
                    break;
                }
                catch (HttpRequestException) { await Task.Delay(100, timeout.Token); }
            }
            if (!protobuf)
            {
                var certificatePath = Path.Combine(telemetry, "collector.crt");
                var previousCertificate = await File.ReadAllTextAsync(certificatePath);
                await File.WriteAllTextAsync(Path.Combine(telemetry, "collector.key"), "interrupted write");
                Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
                Assert.NotEqual(previousCertificate, await File.ReadAllTextAsync(certificatePath));
                using var afterRestart = new HttpClient(new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null &&
                        certificate.GetCertHashString() == System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(certificatePath).GetCertHashString()
                });
                using var retry = await afterRestart.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces",
                    new StringContent(payload, System.Text.Encoding.UTF8, "application/json"), timeout.Token);
                retry.EnsureSuccessStatusCode();
                using (var mismatchedKey = System.Security.Cryptography.RSA.Create(2048))
                {
                    var oldCertificate = await File.ReadAllTextAsync(certificatePath);
                    await File.WriteAllTextAsync(Path.Combine(telemetry, "collector.key"), mismatchedKey.ExportPkcs8PrivateKeyPem());
                    Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
                    Assert.NotEqual(oldCertificate, await File.ReadAllTextAsync(certificatePath));
                }

                using var expiringKey = System.Security.Cryptography.RSA.Create(2048);
                var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", expiringKey,
                    System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                using var expiringCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
                await File.WriteAllTextAsync(Path.Combine(telemetry, "collector.key"), expiringKey.ExportPkcs8PrivateKeyPem());
                var expiringPem = expiringCertificate.ExportCertificatePem();
                await File.WriteAllTextAsync(certificatePath, expiringPem);
                while (expiringPem == await File.ReadAllTextAsync(certificatePath, timeout.Token))
                    await Task.Delay(100, timeout.Token);
                using var afterRenewal = new HttpClient(new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = handler.ServerCertificateCustomValidationCallback
                });
                while (true)
                {
                    try
                    {
                        using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                        using var response = await afterRenewal.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces", content, timeout.Token);
                        response.EnsureSuccessStatusCode();
                        break;
                    }
                    catch (HttpRequestException) { await Task.Delay(100, timeout.Token); }
                }

            }
            if (protobuf)
            {
                using var writerClient = new HttpClient();
                using var invalid = new ByteArrayContent(Convert.FromHexString("0A26122412220A1000000000000000000000000000000000120801000000000000002A0474657374"));
                invalid.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
                using var invalidResponse = await writerClient.PostAsync($"http://127.0.0.1:{writerPort}/v1/traces", invalid, timeout.Token);
                invalidResponse.EnsureSuccessStatusCode();
                Assert.Contains("Writer rejected: 1 spans", await Run(directory, "status"));
                var hugeName = new string('x', 5 * 1024 * 1024);
                var oversized = "{\"resourceSpans\":[{\"scopeSpans\":[{\"spans\":[{\"traceId\":\"02000000000000000000000000000000\",\"spanId\":\"0200000000000000\",\"name\":\"" + hugeName + "\"}]}]}]}";
                using var largeResponse = await client.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces",
                    new StringContent(oversized, System.Text.Encoding.UTF8, "application/json"), timeout.Token);
                largeResponse.EnsureSuccessStatusCode();
                string status;
                do
                {
                    status = await Run(directory, "status");
                    if (!status.Contains("Collector export loss: 1")) await Task.Delay(250, timeout.Token);
                } while (!status.Contains("Collector export loss: 1"));
                var overQueue = oversized.Replace(hugeName, new string('y', 17 * 1024 * 1024));
                using var queueResponse = await client.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces",
                    new StringContent(overQueue, System.Text.Encoding.UTF8, "application/json"), timeout.Token);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, queueResponse.StatusCode);
                do
                {
                    status = await Run(directory, "status");
                    if (!status.Contains("Collector queue rejected: 1")) await Task.Delay(250, timeout.Token);
                } while (!status.Contains("Collector queue rejected: 1"));
            }
            using var apiClient = new HttpClient();
            while (!(await apiClient.GetStringAsync($"http://127.0.0.1:{apiPort}/api/telemetry/traces/01000000000000000000000000000000/spans", timeout.Token)).Contains(protobuf ? "test" : "https-json"))
                await Task.Delay(100, timeout.Token);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Collector_recovers_after_certificate_read_access_returns()
    {
#if !DEBUG
        return;
#else
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-collector-access-").FullName;
        using var api = new TcpListener(IPAddress.Loopback, 0);
        using var writer = new TcpListener(IPAddress.Loopback, 0);
        using var receiver = new TcpListener(IPAddress.Loopback, 0);
        api.Start(); writer.Start(); receiver.Start();
        var apiPort = ((IPEndPoint)api.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writer.LocalEndpoint).Port;
        var receiverPort = ((IPEndPoint)receiver.LocalEndpoint).Port;
        api.Stop(); writer.Stop(); receiver.Stop();
        var telemetry = Path.Combine(directory, "data", "telemetry");
        Directory.CreateDirectory(telemetry);
        await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), $"{{\"enabled\":true,\"receiverPort\":{receiverPort}}}");
        var certificate = Path.Combine(telemetry, "collector.crt");
        var accessGate = Path.Combine(directory, "deny-certificate-access");
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, certificateAccessGate: accessGate);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            string status;
            do
            {
                status = await Run(directory, "status");
                if (!status.Contains("Collector is running")) await Task.Delay(100, timeout.Token);
            } while (!status.Contains("Collector is running"));
            Assert.DoesNotContain("Collector could not start", status);
            await File.WriteAllTextAsync(accessGate, "deny");
            do
            {
                status = await Run(directory, "status");
                if (!status.Contains("Collector could not start")) await Task.Delay(100, timeout.Token);
            } while (!status.Contains("Collector could not start"));
            Assert.Contains("Collector is unavailable", status);
            File.Delete(accessGate);
            do
            {
                status = await Run(directory, "status");
                if (!status.Contains("Collector is running")) await Task.Delay(100, timeout.Token);
            } while (!status.Contains("Collector is running"));
            using var client = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null &&
                    cert.GetCertHashString() == System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(certificate).GetCertHashString()
            });
            using var response = await client.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces",
                new StringContent("{\"resourceSpans\":[]}", System.Text.Encoding.UTF8, "application/json"), timeout.Token);
            response.EnsureSuccessStatusCode();
        }
        finally
        {
            if (File.Exists(accessGate)) File.Delete(accessGate);
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
#endif
    }

    [Fact]
    public async Task Invalid_collection_settings_leave_core_and_trace_inspection_available()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-invalid-collection-config-").FullName;
        using var apiReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerReservation = new TcpListener(IPAddress.Loopback, 0);
        using var receiverReservation = new TcpListener(IPAddress.Loopback, 0);
        apiReservation.Start();
        writerReservation.Start();
        receiverReservation.Start();
        var apiPort = ((IPEndPoint)apiReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerReservation.LocalEndpoint).Port;
        var receiverPort = ((IPEndPoint)receiverReservation.LocalEndpoint).Port;
        apiReservation.Stop();
        writerReservation.Stop();
        receiverReservation.Stop();
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            Assert.Contains("Collector is disabled", await Run(directory, "status"));
            var telemetry = Path.Combine(directory, "data", "telemetry");
            Directory.CreateDirectory(telemetry);
            var config = Path.Combine(telemetry, "config.json");
            await File.WriteAllTextAsync(config, $$"""{"enabled":true,"receiverPort":{{receiverPort}}}""");
            Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
            Assert.Contains("Collector is running", await Run(directory, "status"));

            await File.WriteAllTextAsync(config, """{"enabled":true,"receiverPort":0}""");
            Assert.Contains("Invalid telemetry configuration", await Run(directory, "service restart telemetry-storage", expectedExitCode: 1));

            using var api = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/projects", timeout.Token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/telemetry/traces", timeout.Token)).StatusCode);
            Assert.Contains("Collector is disabled", await Run(directory, "status"));

            await File.WriteAllTextAsync(config, """{"enabled":false}""");
            Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
            Assert.DoesNotContain("Telemetry configuration failure", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Storage_restart_applies_manual_collection_settings_without_restarting_the_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-telemetry-config-").FullName;
        using var apiReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerReservation = new TcpListener(IPAddress.Loopback, 0);
        apiReservation.Start();
        writerReservation.Start();
        var apiPort = ((IPEndPoint)apiReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerReservation.LocalEndpoint).Port;
        apiReservation.Stop();
        writerReservation.Stop();
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            var host = (await Run(directory, "start")).Split('\n')[0];
            var configDirectory = Path.Combine(directory, "data", "telemetry");
            Directory.CreateDirectory(configDirectory);
            await File.WriteAllTextAsync(Path.Combine(configDirectory, "config.json"), "{\"enabled\":true}");
            Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
            Assert.Contains("(collection)", await Run(directory, "status"));
            Assert.Equal(host, (await Run(directory, "start")).Split('\n')[0]);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Project_commands_register_list_and_unregister_without_touching_local_data()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-register-").FullName;
        var repo = Path.Combine(directory, "repo");
        var control = Path.Combine(directory, "control");
        var storage = Path.Combine(directory, "storage");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        try
        {
            Directory.CreateDirectory(repo);
            using var git = Process.Start(new ProcessStartInfo("git") { WorkingDirectory = repo, ArgumentList = { "init", "--quiet" } })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            var local = Path.Combine(repo, ".cylon");
            Directory.CreateDirectory(local);
            await File.WriteAllTextAsync(Path.Combine(local, "keep"), "existing data");
            var legacyDatabase = Path.Combine(local, "work-items.sqlite");
            await File.WriteAllTextAsync(legacyDatabase, "legacy database bytes");
            await Run(directory, "init", 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            var first = await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var second = await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Run(repo, "start", controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Run(repo, "status", controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Run(repo, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Equal("legacy database bytes", await File.ReadAllTextAsync(legacyDatabase));
            Assert.Equal(new[] { "keep", "work-items.sqlite" }, Directory.GetFiles(local).Select(Path.GetFileName).Order().ToArray());
            Assert.Equal(first.Split('\n')[0], second.Split('\n')[0]);
            var workspace = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains(workspace.Trim(), second);
            using (var branch = Process.Start(new ProcessStartInfo("git") { WorkingDirectory = repo, ArgumentList = { "switch", "--orphan", "other" }, RedirectStandardError = true })!)
            {
                var branchError = await branch.StandardError.ReadToEndAsync();
                await branch.WaitForExitAsync();
                Assert.True(branch.ExitCode == 0, branchError);
            }
            await Run(repo, "workspace", expectedExitCode: 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            var other = await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var otherWorkspace = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains(otherWorkspace.Trim(), other);
            Assert.NotEqual(workspace.Trim(), otherWorkspace.Trim());
            var list = await Run(directory, "project list", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains("repo", list);
            Assert.Contains(Path.Combine(repo, ".git"), list);
            var current = await Run(repo, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var id = current.Split('\t')[0];
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.ToString().TrimEnd('/'));
            client.DefaultRequestHeaders.Add("X-Cylon-Project", id);
            var created = await client.PostAsJsonAsync("/api/work-items", new { title = "Retained work", description = "Keep this record", kind = "general", difficulty = "low", attribution = new { kind = "agent" } });
            created.EnsureSuccessStatusCode();
            var retained = Assert.Single(Directory.GetFiles(storage, id + ".sqlite", SearchOption.AllDirectories));
            await Run(repo, "project unregister", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.DoesNotContain(id, await Run(directory, "project list", controlDirectory: control, dataDirectory: storage, centralPort: port));
            Assert.Equal("existing data", await File.ReadAllTextAsync(Path.Combine(local, "keep")));
            Assert.True(File.Exists(retained));
            await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.DoesNotContain(id, await Run(repo, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port));
        }
        finally
        {
            await Run(directory, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Directory.Delete(directory, true);
        }
    }


    [Fact]
    public async Task Resolve_joins_central_conflicts_and_exports_the_resolution()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-resolve-").FullName;
        var repo = Path.Combine(directory, "repo");
        var control = Path.Combine(directory, "control");
        var storage = Path.Combine(directory, "storage");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        try
        {
            Directory.CreateDirectory(repo);
            using var git = Process.Start(new ProcessStartInfo("git") { WorkingDirectory = repo, ArgumentList = { "init", "--quiet", "--initial-branch=main" } })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var project = (await Run(repo, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port)).Split('\t')[0];
            var workspace = (await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port)).Trim();
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.ToString().TrimEnd('/'));
            client.DefaultRequestHeaders.Add("X-Cylon-Project", project);
            client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace);
            var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new { reference = "concept:test/resolve", markdown = "# Resolve", title = "Resolve", description = "", type = "guidance", attribution = new { kind = "agent" } });
            created.EnsureSuccessStatusCode();
            var initial = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<KnowledgeEventFile>(), attribution = new { kind = "agent" } });
            var snapshot = (await initial.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>())!;
            var root = Assert.Single(snapshot.Events);
            var document = KnowledgeEventCodec.Decode(root).Document;
            var left = KnowledgeEventCodec.Encode(new(document with { Revision = 2, Title = "Left" }, [root.Id]));
            var right = KnowledgeEventCodec.Encode(new(document with { Revision = 2, Title = "Right" }, [root.Id]));
            var conflict = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = new[] { left, right }, attribution = new { kind = "agent" } });
            conflict.EnsureSuccessStatusCode();
            Assert.Single((await conflict.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>())!.Conflicts);
            var mismatch = await Run(repo, $"knowledge resolve {left.Id} {root.Id}", expectedExitCode: 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains("do not match", mismatch);
            var stillConflicted = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<KnowledgeEventFile>(), attribution = new { kind = "agent" } });
            Assert.Single((await stillConflicted.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>())!.Conflicts);
            await Run(repo, $"knowledge resolve {left.Id}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var final = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<KnowledgeEventFile>(), attribution = new { kind = "agent" } });
            var result = (await final.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>())!;
            Assert.Empty(result.Conflicts);
            var joined = Assert.Single(result.Events, file => KnowledgeEventCodec.Decode(file).Parents.Count == 2);
            Assert.Equal("Left", KnowledgeEventCodec.Decode(joined).Document.Title);
            Assert.Equal(new[] { left.Id, right.Id }.Order(), KnowledgeEventCodec.Decode(joined).Parents.Order());
            Assert.Equal(joined.Bytes, await File.ReadAllBytesAsync(Path.Combine(repo, "knowledge-events", joined.Id)));
        }
        finally
        {
            await Run(directory, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Retention_runs_with_collection_disabled_and_preserves_work_and_retrospectives()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-retention-").FullName;
        using var apiReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerReservation = new TcpListener(IPAddress.Loopback, 0);
        apiReservation.Start(); writerReservation.Start();
        var apiPort = ((IPEndPoint)apiReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerReservation.LocalEndpoint).Port;
        apiReservation.Stop(); writerReservation.Stop();
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: true, retentionDays: "0.00012", cleanupSeconds: "1");
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.ToString().TrimEnd('/'));
            using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Retention", attribution = new { kind = "agent" } }, timeout.Token);
            projectResponse.EnsureSuccessStatusCode();
            using var project = JsonDocument.Parse(await projectResponse.Content.ReadAsStringAsync(timeout.Token));
            var projectId = project.RootElement.GetProperty("id").GetGuid().ToString();
            client.DefaultRequestHeaders.Add("X-Cylon-Project", projectId);
            using var itemResponse = await client.PostAsJsonAsync("/api/work-items", new { title = "Preserved work", description = "test", kind = "general", difficulty = "low", attribution = new { kind = "agent" } }, timeout.Token);
            itemResponse.EnsureSuccessStatusCode();
            var item = await itemResponse.Content.ReadFromJsonAsync<WorkItemIdResponse>(timeout.Token);
            var itemPath = $"/api/work-items/{item!.Id}";
            var retrospective = await CompleteRetrospective(client, itemPath, timeout.Token);
            client.DefaultRequestHeaders.Remove("X-Cylon-Project");
            var tracePath = "/api/telemetry/traces/01000000000000000000000000000000/spans";
            (await client.GetAsync(tracePath, timeout.Token)).EnsureSuccessStatusCode();
            using var packet = new ByteArrayContent(Convert.FromHexString("0A26122412220A1001000000000000000000000000000000120801000000000000002A0474657374"));
            packet.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync($"http://127.0.0.1:{writerPort}/v1/traces", packet, timeout.Token)).EnsureSuccessStatusCode();
            Assert.Contains("test", await client.GetStringAsync(tracePath, timeout.Token));
            await Task.Delay(6000, timeout.Token);
            using var later = new ByteArrayContent(Convert.FromHexString("0A27122512230A1001000000000000000000000000000000120802000000000000002A056C61746572"));
            later.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
            (await client.PostAsync($"http://127.0.0.1:{writerPort}/v1/traces", later, timeout.Token)).EnsureSuccessStatusCode();
            await Run(directory, "stop");
            await Task.Delay(5000, timeout.Token);
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: false, retentionDays: "0.00012", cleanupSeconds: "1");
            string result;
            do { result = await client.GetStringAsync(tracePath, timeout.Token); if (result.Contains("test")) await Task.Delay(100, timeout.Token); }
            while (result.Contains("test"));
            Assert.Contains("later", result);
            while ((await client.GetStringAsync(tracePath, timeout.Token)).Contains("later")) await Task.Delay(100, timeout.Token);
            client.DefaultRequestHeaders.Add("X-Cylon-Project", projectId);
            Assert.Contains("Preserved work", await client.GetStringAsync(itemPath, timeout.Token));
            Assert.Equal(retrospective, await client.GetStringAsync($"{itemPath}/retrospective", timeout.Token));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    private static async Task<string> CompleteRetrospective(HttpClient client, string itemPath, CancellationToken token)
    {
        var attribution = new { kind = "agent" };

        async Task<HttpResponseMessage> Post(string action, object body, bool requiresVersion = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{itemPath}/{action}");
            request.Content = JsonContent.Create(body);
            if (requiresVersion)
            {
                using var item = await client.GetAsync(itemPath, token);
                item.EnsureSuccessStatusCode();
                request.Headers.IfMatch.Add(item.Headers.ETag!);
            }
            var response = await client.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            return response;
        }

        using var ready = await Post("ready", new { attribution });
        Guid executionId = default;
        // Three attempts qualify the item for a retrospective regardless of its generated ID.
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var started = await Post("executions", new { provider = "unknown", model = "unknown", attribution });
            executionId = (await started.Content.ReadFromJsonAsync<WorkExecutionIdResponse>(token))!.Id;
            var executionPath = $"executions/{executionId}";
            var success = attempt == 3;
            using var completed = await Post($"{executionPath}/complete", new
            {
                outcome = success ? "succeeded" : "failed", summary = "Test attempt.", attribution
            });
            using var reviewed = success
                ? await Post($"{executionPath}/review/success", new { criterionResults = Array.Empty<object>(), attribution })
                : await Post($"{executionPath}/review/failure", new
                {
                    recoveryDecision = "retry", cause = "Test failure.", recommendation = "Retry.", attribution
                });
        }

        using var retrospectiveStarted = await Post("retrospective/start", new { attribution }, requiresVersion: false);
        var criteria = Enum.GetNames<RetrospectiveCriterion>().Select(criterion => new
        {
            criterion = JsonNamingPolicy.CamelCase.ConvertName(criterion),
            rating = "insufficientEvidence",
            explanation = "The recorded execution summary has limited evidence.",
            evidenceReferences = new[] { $"execution:{executionId}" }
        }).ToArray();
        using var retrospectiveCompleted = await Post("retrospective/complete", new
        {
            criteria, missingEvidence = Array.Empty<object>(), attribution
        }, requiresVersion: false);
        return await retrospectiveCompleted.Content.ReadAsStringAsync(token);
    }

    [Fact]
    public async Task Collector_can_stop_and_restart_without_stopping_storage_or_the_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-collector-control-").FullName;
        using var apiPortReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerPortReservation = new TcpListener(IPAddress.Loopback, 0);
        using var receiverPortReservation = new TcpListener(IPAddress.Loopback, 0);
        apiPortReservation.Start();
        writerPortReservation.Start();
        receiverPortReservation.Start();
        var apiPort = ((IPEndPoint)apiPortReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerPortReservation.LocalEndpoint).Port;
        var receiverPort = ((IPEndPoint)receiverPortReservation.LocalEndpoint).Port;
        apiPortReservation.Stop();
        writerPortReservation.Stop();
        receiverPortReservation.Stop();
        var telemetry = Path.Combine(directory, "data", "telemetry");
        Directory.CreateDirectory(telemetry);
        await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), $"{{\"enabled\":true,\"receiverPort\":{receiverPort}}}");
        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (!(await Run(directory, "status")).Contains("Collector is running"))
                await Task.Delay(100, timeout.Token);
            var host = (await Run(directory, "start")).Split('\n')[0];
            Assert.Contains("stopped", await Run(directory, "service stop collector"));
            var status = await Run(directory, "status");
            Assert.Contains("Collector is stopped", status);
            Assert.Contains("Telemetry storage is running", status);
            await Task.Delay(1500, timeout.Token);
            Assert.Contains("Collector is stopped", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "service restart collector"));
            Assert.Contains("Collector is running", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "service stop telemetry-writer"));
            status = await Run(directory, "status");
            Assert.Contains("Telemetry storage is stopped", status);
            Assert.Contains("Collector is running", status);
            await Task.Delay(1500, timeout.Token);
            Assert.Contains("Telemetry storage is stopped", await Run(directory, "status"));
            if (OperatingSystem.IsLinux())
            {
                var configPath = Path.Combine(telemetry, "collector.yaml");
                var collectorPid = Directory.EnumerateDirectories("/proc")
                    .Select(Path.GetFileName).Where(name => int.TryParse(name, out _))
                    .Select(name => (name, path: $"/proc/{name}/cmdline"))
                    .Where(entry => { try { return File.ReadAllText(entry.path).Contains(configPath, StringComparison.Ordinal); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } })
                    .Select(entry => int.Parse(entry.name!)).Single();
                using var collectorProcess = Process.GetProcessById(collectorPid);
                collectorProcess.Kill();
                await collectorProcess.WaitForExitAsync(timeout.Token);
                do
                {
                    status = await Run(directory, "status");
                    if (!status.Contains("Collector exited unexpectedly")) await Task.Delay(50, timeout.Token);
                } while (!status.Contains("Collector exited unexpectedly"));
                Assert.Contains("Collector is unavailable", status);
                var retryWait = Stopwatch.StartNew();
                do
                {
                    await Task.Delay(50, timeout.Token);
                    status = await Run(directory, "status");
                } while (!status.Contains("Collector is running"));
                Assert.True(retryWait.Elapsed >= TimeSpan.FromMilliseconds(400), $"Collector restarted after {retryWait.Elapsed}.");
            }
            Assert.Contains("ready", await Run(directory, "service restart collector"));
            using var sender = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null &&
                    certificate.GetCertHashString() == System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Path.Combine(telemetry, "collector.crt")).GetCertHashString()
            });
            using var packet = new StringContent("{\"resourceSpans\":[{\"scopeSpans\":[{\"spans\":[{\"traceId\":\"01000000000000000000000000000000\",\"spanId\":\"0100000000000000\",\"name\":\"buffered\"}]}]}]}", System.Text.Encoding.UTF8, "application/json");
            (await sender.PostAsync($"https://127.0.0.1:{receiverPort}/v1/traces", packet, timeout.Token)).EnsureSuccessStatusCode();
            Assert.Contains("ready", await Run(directory, "service restart telemetry-writer"));
            Assert.Contains("Collector is running", await Run(directory, "status"));
            using var api = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            while (!(await api.GetStringAsync("/api/telemetry/traces/01000000000000000000000000000000/spans", timeout.Token)).Contains("buffered"))
                await Task.Delay(100, timeout.Token);
            if (OperatingSystem.IsLinux())
            {
                var database = Path.Combine(telemetry, "traces.sqlite");
                var writerPid = Directory.EnumerateDirectories("/proc")
                    .Select(Path.GetFileName).Where(name => int.TryParse(name, out _))
                    .Select(name => (name, path: $"/proc/{name}/environ"))
                    .Where(entry => { try { return File.ReadAllText(entry.path).Contains($"Telemetry__DatabasePath={database}\0", StringComparison.Ordinal); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } })
                    .Select(entry => int.Parse(entry.name!)).Single();
                using var writer = Process.GetProcessById(writerPid);
                writer.Kill();
                await writer.WaitForExitAsync(timeout.Token);
                do
                {
                    status = await Run(directory, "status");
                    if (!status.Contains("telemetry storage process exited unexpectedly")) await Task.Delay(100, timeout.Token);
                } while (!status.Contains("telemetry storage process exited unexpectedly"));
                Assert.Contains("Collector exited unexpectedly", status);
                do
                {
                    status = await Run(directory, "status");
                    if (!status.Contains("Telemetry storage is running")) await Task.Delay(100, timeout.Token);
                } while (!status.Contains("Telemetry storage is running"));
                Assert.Contains("Collector exited unexpectedly", status);
                Assert.Contains("telemetry storage process exited unexpectedly", status);
                Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/projects", timeout.Token)).StatusCode);
            }
            await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), "{\"enabled\":false}");
            Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
            status = await Run(directory, "status");
            Assert.Contains("Collector is disabled", status);
            Assert.Contains("Telemetry storage is idle", status);
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/projects", timeout.Token)).StatusCode);
            Assert.Equal(host, (await Run(directory, "start")).Split('\n')[0]);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("service stop collector")]
    [InlineData("service restart collector")]
    [InlineData("service stop telemetry-storage")]
    [InlineData("service restart telemetry-storage")]
    public async Task Stop_controls_report_collector_drain_timeout(string command)
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-collector-timeout-").FullName;
        static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var telemetry = Path.Combine(directory, "data", "telemetry");
        Directory.CreateDirectory(telemetry);
        await File.WriteAllTextAsync(Path.Combine(telemetry, "config.json"), $"{{\"enabled\":true,\"receiverPort\":{FreePort()}}}");
        Process? collector = null;
        try
        {
            await Run(directory, "start", centralPort: FreePort(), writerPort: FreePort());
            await WaitForCollector(directory);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var configPath = Path.Combine(telemetry, "collector.yaml");
            var collectorPid = Directory.EnumerateDirectories("/proc")
                .Select(Path.GetFileName).Where(name => int.TryParse(name, out _))
                .Select(name => (name, path: $"/proc/{name}/cmdline"))
                .Where(entry => { try { return File.ReadAllText(entry.path).Contains(configPath, StringComparison.Ordinal); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } })
                .Select(entry => int.Parse(entry.name!)).Single();
            collector = Process.GetProcessById(collectorPid);
            using (var stop = Process.Start("kill", $"-STOP {collectorPid}")!)
            {
                await stop.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, stop.ExitCode);
            }
            Assert.Contains("Collector did not drain within five seconds", await Run(directory, command, expectedExitCode: 1));
            if (command.Contains("telemetry-storage"))
                Assert.Contains("Telemetry storage is stopped", await Run(directory, "status"));
            if (command.Contains("collector"))
                Assert.Contains("Collector is stopped", await Run(directory, "status"));
        }
        finally
        {
            if (collector is { HasExited: false }) collector.Kill();
            collector?.Dispose();
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Storage_restart_preserves_ingested_traces_and_the_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-telemetry-restart-").FullName;
        using var apiPortReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerPortReservation = new TcpListener(IPAddress.Loopback, 0);
        apiPortReservation.Start();
        writerPortReservation.Start();
        var apiPort = ((IPEndPoint)apiPortReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerPortReservation.LocalEndpoint).Port;
        apiPortReservation.Stop();
        writerPortReservation.Stop();

        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: true);
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var tracePath = "/api/telemetry/traces/01000000000000000000000000000000/spans";
            (await client.GetAsync(tracePath, timeout.Token)).EnsureSuccessStatusCode();

            // The packet contains one resource, one scope, and one span named "test".
            using var packet = new ByteArrayContent(Convert.FromHexString(
                "0A26122412220A1001000000000000000000000000000000120801000000000000002A0474657374"));
            packet.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");
            var writerAddress = $"http://127.0.0.1:{writerPort}";
            (await client.PostAsync(writerAddress + "/v1/traces", packet, timeout.Token)).EnsureSuccessStatusCode();
            Assert.Contains("\"name\":\"test\"", await client.GetStringAsync(tracePath, timeout.Token));

            var hostStatus = (await Run(directory, "start")).Split('\n')[0];
            Assert.Contains("stopped", await Run(directory, "service stop telemetry-storage"));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(tracePath, timeout.Token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/projects", timeout.Token)).StatusCode);
            Assert.Contains("stopped", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "service restart telemetry-storage"));
            Assert.Contains("\"name\":\"test\"", await client.GetStringAsync(tracePath, timeout.Token));
            Assert.Equal(hostStatus, (await Run(directory, "start")).Split('\n')[0]);

            await Run(directory, "stop");
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort, collectTelemetry: false);
            Assert.Contains("Telemetry storage is idle", await Run(directory, "status"));
            Assert.Contains("\"name\":\"test\"", await client.GetStringAsync(tracePath, timeout.Token));
            using var purge = new HttpRequestMessage(HttpMethod.Delete, "/api/telemetry/traces")
            {
                Content = JsonContent.Create(new { })
            };
            purge.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            (await client.SendAsync(purge, timeout.Token)).EnsureSuccessStatusCode();
            Assert.DoesNotContain("\"name\":\"test\"", await client.GetStringAsync(tracePath, timeout.Token));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Disabled_collection_starts_storage_for_trace_queries_and_stops_it_when_idle()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-telemetry-host-").FullName;
        using var apiPortReservation = new TcpListener(IPAddress.Loopback, 0);
        using var writerPortReservation = new TcpListener(IPAddress.Loopback, 0);
        apiPortReservation.Start();
        writerPortReservation.Start();
        var apiPort = ((IPEndPoint)apiPortReservation.LocalEndpoint).Port;
        var writerPort = ((IPEndPoint)writerPortReservation.LocalEndpoint).Port;
        apiPortReservation.Stop();
        writerPortReservation.Stop();

        try
        {
            await Run(directory, "start", centralPort: apiPort, writerPort: writerPort);
            Assert.Contains("Telemetry storage is idle", await Run(directory, "status"));
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var purge = new HttpRequestMessage(HttpMethod.Delete, "/api/telemetry/traces")
            {
                Content = JsonContent.Create(new { })
            };
            purge.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(purge)).StatusCode);
            var response = await client.GetAsync("/api/telemetry/traces");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("{\"items\":[],\"nextCursor\":null}", await response.Content.ReadAsStringAsync());

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!(await Run(directory, "status")).Contains("Telemetry storage is idle"))
                await Task.Delay(100, timeout.Token);

            using var conflictingListener = new TcpListener(IPAddress.Loopback, writerPort);
            conflictingListener.Start();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/telemetry/traces")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/projects")).StatusCode);
            Assert.Contains($"127.0.0.1:{writerPort}", await Run(directory, "status"));
            conflictingListener.Stop();

            while ((await client.GetAsync("/api/telemetry/traces", timeout.Token)).StatusCode != HttpStatusCode.OK)
                await Task.Delay(100, timeout.Token);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Workspace_exports_central_events_without_creating_a_commit()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-sync-").FullName;
        var repo = Path.Combine(directory, "repo");
        var control = Path.Combine(directory, "control");
        var storage = Path.Combine(directory, "storage");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        async Task Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["CYLON_TEST_USER_CONTROL"] = control;
            start.Environment["CYLON_HOME"] = storage;
            start.Environment["CYLON_API_PORT"] = port.ToString();
            using var process = Process.Start(start)!;
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, error);
        }
        try
        {
            Directory.CreateDirectory(repo);
            await Git("init", "--quiet", "--initial-branch=main");
            await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Git("config", "--local", "cylon.knowledgeHookCli", ProbePath);
            await Run(directory, "start", controlDirectory: control, dataDirectory: storage, centralPort: port);
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.ToString().TrimEnd('/'));
            var current = await Run(repo, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var project = Guid.Parse(current.Split('\t')[0]);
            client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
            var registered = await client.PostAsJsonAsync("/api/workspaces", new { branch = "main", attribution = new { kind = "agent" } });
            using var workspaceJson = System.Text.Json.JsonDocument.Parse(await registered.Content.ReadAsStringAsync());
            var workspace = workspaceJson.RootElement.GetProperty("id").GetGuid();
            client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.ToString());
            await Git("hook", "run", "pre-commit");
            var concept = await client.PostAsJsonAsync("/api/knowledge/concepts", new { reference = "concept:test/export", markdown = "# Export", title = "Export", description = "", type = "guidance", sources = new[] { new { resource = "user-file" } }, attribution = new { kind = "agent" } });
            concept.EnsureSuccessStatusCode();
            await Run(directory, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            using (var occupied = new TcpListener(IPAddress.Loopback, port))
            {
                occupied.Start();
                var hookFailure = await Run(repo, "knowledge hook pre-commit", expectedExitCode: 1,
                    controlDirectory: control, dataDirectory: storage, centralPort: port);
                Assert.Contains("failed", hookFailure, StringComparison.OrdinalIgnoreCase);
                Assert.False(Directory.Exists(Path.Combine(repo, "knowledge-events")));
            }
            if (!OperatingSystem.IsWindows())
            {
                var exportShim = Path.Combine(directory, "export-shim");
                Directory.CreateDirectory(exportShim);
                var marker = Path.Combine(directory, "export-check");
                var exportScript = Path.Combine(exportShim, "git");
                await File.WriteAllTextAsync(exportScript, $"#!/bin/sh\nif [ \"$1\" = symbolic-ref ]; then\n  if [ -f '{marker}.second' ]; then /usr/bin/git symbolic-ref HEAD refs/heads/switched; elif [ -f '{marker}' ]; then touch '{marker}.second'; else touch '{marker}'; fi\nfi\nexec /usr/bin/git \"$@\"\n");
                File.SetUnixFileMode(exportScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var exportFailure = await Run(repo, "knowledge hook pre-commit", expectedExitCode: 1,
                    controlDirectory: control, dataDirectory: storage, centralPort: port, gitDirectory: exportShim);
                Assert.Contains("changed", exportFailure);
                Assert.Empty(await GitOutput(repo, "diff", "--cached", "--name-only"));
                await Git("symbolic-ref", "HEAD", "refs/heads/main");
                var shim = Path.Combine(directory, "switch-shim");
                Directory.CreateDirectory(shim);
                var script = Path.Combine(shim, "git");
                await File.WriteAllTextAsync(script, "#!/bin/sh\nif [ \"$1\" = add ]; then /usr/bin/git symbolic-ref HEAD refs/heads/switched; fi\nexec /usr/bin/git \"$@\"\n");
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var switched = await Run(repo, "knowledge hook pre-commit", expectedExitCode: 1,
                    controlDirectory: control, dataDirectory: storage, centralPort: port, gitDirectory: shim);
                Assert.Contains("changed", switched);
                Assert.Empty(await GitOutput(repo, "diff", "--cached", "--name-only"));
                await Git("symbolic-ref", "HEAD", "refs/heads/main");
            }
            await File.WriteAllTextAsync(Path.Combine(repo, "user-file"), "Keep staged changes.");
            await Git("add", "user-file");
            await Git("hook", "run", "pre-commit");
            Assert.Contains("user-file", await GitOutput(repo, "diff", "--cached", "--name-only"));
            var exported = Assert.Single(Directory.GetFiles(Path.Combine(repo, "knowledge-events")));
            Assert.Contains("knowledge-events/" + Path.GetFileName(exported), await GitOutput(repo, "diff", "--cached", "--name-only"));
            Assert.False(File.Exists(Path.Combine(repo, ".git", "refs", "heads", "main")));
            var output = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains(workspace.ToString(), output);
            Assert.False(File.Exists(Path.Combine(repo, ".git", "refs", "heads", "main")));
            await Git("config", "user.name", "Test");
            await Git("config", "user.email", "test@example.invalid");
            await Git("add", "knowledge-events");
            await Git("commit", "--quiet", "-m", "first");
            await Git("commit", "--quiet", "--allow-empty", "-m", "second");
            await File.WriteAllTextAsync(Path.Combine(repo, "user-file"), "Ignore working tree edits.");
            var source = await client.GetStringAsync("/api/knowledge/documents/by-reference?reference=source%3Auser-file");
            Assert.Contains("Keep staged changes.", source);
            Assert.DoesNotContain("Ignore working tree edits.", source);
            if (!OperatingSystem.IsWindows())
            {
                var shim = Path.Combine(directory, "shim");
                Directory.CreateDirectory(shim);
                var marker = Path.Combine(directory, "branch-check");
                var script = Path.Combine(shim, "git");
                await File.WriteAllTextAsync(script, $"#!/bin/sh\nif [ \"$1\" = symbolic-ref ]; then\n  if [ -f '{marker}' ]; then /usr/bin/git reset --hard HEAD~1 >/dev/null; else touch '{marker}'; fi\nfi\nexec /usr/bin/git \"$@\"\n");
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var changed = await Run(repo, "workspace", expectedExitCode: 1, controlDirectory: control, dataDirectory: storage, centralPort: port, gitDirectory: shim);
                Assert.Contains("changed", changed);
                Assert.DoesNotContain(workspace.ToString(), changed);
            }
            if (!OperatingSystem.IsWindows())
            {
                var completionShim = Path.Combine(directory, "completion-shim");
                Directory.CreateDirectory(completionShim);
                var entered = Path.Combine(completionShim, "entered");
                var release = Path.Combine(completionShim, "release");
                var script = Path.Combine(completionShim, "git");
                await File.WriteAllTextAsync(script, $"""
                    #!/bin/sh
                    if [ "$1" = ls-tree ] && [ "$#" = 4 ]; then
                      touch '{entered}'
                      for attempt in $(seq 1 200); do
                        if [ -f '{release}' ]; then exec /usr/bin/git "$@"; fi
                        sleep 0.05
                      done
                      exit 1
                    fi
                    exec /usr/bin/git "$@"
                    """);
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var stale = Run(repo, "workspace", expectedExitCode: 1,
                    controlDirectory: control, dataDirectory: storage, centralPort: port, gitDirectory: completionShim);
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    while (!File.Exists(entered))
                        await Task.Delay(25, timeout.Token);
                    using var edited = await client.PostAsJsonAsync("/api/knowledge/concepts", new
                    {
                        reference = "concept:test/concurrent-export", markdown = "# Concurrent export",
                        title = "Concurrent export", description = "", type = "guidance", attribution = new { kind = "agent" }
                    });
                    edited.EnsureSuccessStatusCode();
                }
                finally { await File.WriteAllTextAsync(release, ""); }
                var rejected = await stale;
                Assert.Contains("knowledge_snapshot_changed", rejected);
                Assert.DoesNotContain(workspace.ToString(), rejected);
                var retried = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
                Assert.Equal(workspace, Guid.Parse(retried.Trim()));
                Assert.Contains(Directory.GetFiles(Path.Combine(repo, "knowledge-events")), path =>
                    KnowledgeEventCodec.Decode(new(Path.GetFileName(path), File.ReadAllBytes(path)))
                        .Document.Reference == "concept:test/concurrent-export");
            }
            var clone = Path.Combine(directory, "clone");
            using (var cloneProcess = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory, ArgumentList = { "clone", "--quiet", repo, clone }, RedirectStandardError = true
            })!)
            {
                var cloneError = await cloneProcess.StandardError.ReadToEndAsync();
                await cloneProcess.WaitForExitAsync();
                Assert.True(cloneProcess.ExitCode == 0, cloneError);
            }
            await Run(clone, $"project link {project}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var existingPath = Assert.Single(Directory.GetFiles(Path.Combine(clone, "knowledge-events")));
            var existing = KnowledgeEventCodec.Decode(new(Path.GetFileName(existingPath), await File.ReadAllBytesAsync(existingPath)));
            var learned = KnowledgeEventCodec.Encode(new(existing.Document with
            {
                Id = Guid.NewGuid(), Reference = "concept:test/from-clone", Title = "From clone"
            }, []));
            await File.WriteAllBytesAsync(Path.Combine(clone, "knowledge-events", learned.Id), learned.Bytes);
            async Task CloneGit(params string[] args)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = clone, RedirectStandardError = true };
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                var gitError = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                Assert.True(process.ExitCode == 0, gitError);
            }
            await CloneGit("config", "user.name", "Test");
            await CloneGit("config", "user.email", "test@example.invalid");
            await CloneGit("add", "knowledge-events");
            await CloneGit("commit", "--quiet", "-m", "clone event");
            await Run(clone, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Git("hook", "run", "post-merge");
            Assert.Equal(learned.Bytes, await File.ReadAllBytesAsync(Path.Combine(repo, "knowledge-events", learned.Id)));
            var eventPath = Directory.GetFiles(Path.Combine(repo, "knowledge-events")).First(path => Path.GetFileName(path) != learned.Id);
            async Task<string> LastSynchronized()
            {
                using var json = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/workspaces"));
                return Assert.Single(json.RootElement.GetProperty("items").EnumerateArray())
                    .GetProperty("lastSynchronizedAt").GetString()!;
            }
            var lastSynchronized = await LastSynchronized();
            Assert.NotEmpty(lastSynchronized);
            var eventBytes = await File.ReadAllBytesAsync(eventPath);
            await File.WriteAllTextAsync(eventPath, "local damage");
            var failure = await Run(repo, "workspace", expectedExitCode: 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains("differs", failure);
            Assert.Equal("local damage", await File.ReadAllTextAsync(eventPath));
            Assert.Equal(lastSynchronized, await LastSynchronized());
            await File.WriteAllBytesAsync(eventPath, eventBytes);
            await Git("branch", "-m", "renamed");
            var uninitialized = await Run(repo, "workspace", expectedExitCode: 1,
                controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains("Initialize", uninitialized);
            await Run(repo, "init", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var renamed = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.NotEqual(workspace, Guid.Parse(renamed.Trim()));
            await Git("branch", "-m", "main");
            var reused = await Run(repo, "workspace", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Equal(workspace, Guid.Parse(reused.Trim()));
            Assert.Equal(learned.Bytes, await File.ReadAllBytesAsync(Path.Combine(repo, "knowledge-events", learned.Id)));
            Directory.Delete(repo, true);
            Directory.Delete(clone, true);
            Assert.Contains("Keep staged changes.",
                await client.GetStringAsync("/api/knowledge/documents/by-reference?reference=source%3Auser-file"));

        }
        finally
        {
            await Run(directory, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Checkout_commands_link_worktrees_and_relink_moved_clones()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-checkout-").FullName;
        var repo = Path.Combine(directory, "repo");
        var clone = Path.Combine(directory, "clone");
        var moved = Path.Combine(directory, "moved");
        var tree = Path.Combine(directory, "tree");
        var control = Path.Combine(directory, "control");
        var storage = Path.Combine(directory, "storage");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        async Task Git(string cwd, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, error);
        }
        try
        {
            Directory.CreateDirectory(repo);
            await Git(repo, "init", "--quiet");
            await Git(repo, "config", "user.name", "Test");
            await Git(repo, "config", "user.email", "test@example.invalid");
            await Git(repo, "commit", "--allow-empty", "--quiet", "-m", "initial");
            await Git(repo, "worktree", "add", "--quiet", "-b", "other", tree);
            await Git(directory, "clone", "--quiet", repo, clone);
            await Run(directory, "start", controlDirectory: control, dataDirectory: storage, centralPort: port);
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.ToString().TrimEnd('/'));
            var created = await client.PostAsJsonAsync("/api/projects", new { name = "Example", attribution = new { kind = "agent" } });
            created.EnsureSuccessStatusCode();
            using var json = System.Text.Json.JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var id = json.RootElement.GetProperty("id").GetGuid();
            await Run(repo, $"project link {id}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains(id.ToString(), await Run(tree, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port));
            using (var createItem = new HttpRequestMessage(HttpMethod.Post, "/api/work-items"))
            {
                createItem.Headers.Add("X-Cylon-Project", id.ToString());
                createItem.Content = JsonContent.Create(new { title = "Selected project item", description = "test", kind = "general", difficulty = "low", attribution = new { kind = "agent" } });
                (await client.SendAsync(createItem)).EnsureSuccessStatusCode();
            }
            Assert.Contains("Selected project item", await Run(tree, "work list", controlDirectory: control, dataDirectory: storage, centralPort: port));
            await Run(clone, "project current", 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Run(clone, "work list", 1, controlDirectory: control, dataDirectory: storage, centralPort: port);
            await Run(clone, $"project link {id}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            var oldPath = Path.Combine(clone, ".git");
            Directory.Move(clone, moved);
            Assert.Contains($"{oldPath}\tunavailable", await Run(directory, $"project checkouts {id}", controlDirectory: control, dataDirectory: storage, centralPort: port));
            await Run(moved, $"project relink {id} {oldPath}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.Contains(id.ToString(), await Run(moved, "project current", controlDirectory: control, dataDirectory: storage, centralPort: port));
            var links = await Run(directory, $"project checkouts {id}", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Assert.DoesNotContain(oldPath, links);
            Assert.Contains($"{Path.Combine(moved, ".git")}\tavailable", links);
        }
        finally
        {
            await Run(directory, "stop", controlDirectory: control, dataDirectory: storage, centralPort: port);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_starts_the_api_without_a_repository_and_restarts_it_on_the_same_address()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-central-api-").FullName;
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        var address = $"http://127.0.0.1:{port}";
        try
        {
            var storage = Path.Combine(directory, "storage");
            var failed = await Run(directory, "start", expectedExitCode: 1, centralPort: port, dataDirectory: storage);
            Assert.Contains(address, failed);
            var status = await Run(directory, "status");
            Assert.Contains("Cylon host is running", status);
            Assert.Contains("API is unavailable", status);
            Assert.Contains(address, status);
            var hostPid = await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"));

            blocker.Stop();
            Assert.Contains(address, await Run(directory, "service restart api"));
            Assert.True(File.Exists(Path.Combine(storage, "api", "work-items.sqlite")));
            using var client = new HttpClient();
            Assert.True((await client.GetAsync(address + "/openapi/v1.json")).IsSuccessStatusCode);

            Assert.Contains("API stopped", await Run(directory, "service stop api"));
            Assert.Contains("API is stopped", await Run(directory, "status"));
            Assert.Contains(address, await Run(directory, "service restart api"));
            Assert.Equal(hostPid, await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));

            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var api = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            api.Kill();
            await api.WaitForExitAsync();

            Assert.Contains("API is unavailable", await Run(directory, "status"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!(await Run(directory, "status")).Contains($"API is running at '{address}'"))
                await Task.Delay(100, timeout.Token);
            Assert.Equal(hostPid, await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            Assert.Contains("API most recent failure", await Run(directory, "status"));

            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" }
            })!;
            await git.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, git.ExitCode);
            Assert.Contains(address, await Run(directory, "status --host"));
            Assert.Contains(address, await Run(directory, "service restart api --host"));

            using var currentState = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var currentApi = Process.GetProcessById(currentState.RootElement.GetProperty("processId").GetInt32());
            if (OperatingSystem.IsLinux())
                Directory.Move(storage, Path.Combine(directory, "moved-storage"));
            Assert.Contains("host stopped", await Run(directory, "stop"));
            await currentApi.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_commands_repeat_and_recover_after_interruption_outside_git()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.Contains("not running", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Contains("running", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "stop"));
            Assert.Contains("not running", await Run(directory, "stop"));
            Assert.Contains("ready", await Run(directory, "start"));
            var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            using var host = Process.GetProcessById(pid);
            host.Kill();
            await host.WaitForExitAsync();
            Assert.Contains("not running", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Contains("stopped", await Run(directory, "stop"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Start_publishes_a_private_credential_after_an_upgrade()
    {
        if (OperatingSystem.IsWindows())
            return;

        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        var credential = Path.Combine(data, "host-identity");
        await File.WriteAllTextAsync(credential, Guid.Empty.ToString("D"));
        File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        try
        {
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(credential));
            Assert.Contains("stopped", await Run(directory, "stop"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Concurrent_starts_discover_one_host()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Run(directory, "start")));
            Assert.All(results, result => Assert.Contains("ready", result));
            var processIds = results.Select(result =>
            {
                var match = System.Text.RegularExpressions.Regex.Match(result, @"\bprocess (\d+)\b");
                Assert.True(match.Success, "Each start must report the host process it verified.");
                return int.Parse(match.Groups[1].Value);
            });
            var pid = Assert.Single(processIds.Distinct());
            using var host = Process.GetProcessById(pid);
            Assert.False(host.HasExited);
            var credential = await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-identity"));
            Assert.All(results, result => Assert.DoesNotContain(credential, result));
            Assert.Contains("running", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "stop"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Changing_data_directory_reuses_the_users_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-host-test-").FullName;
        var firstData = Path.Combine(directory, "first");
        var secondData = Path.Combine(directory, "second");
        try
        {
            var first = await Run(directory, "start", dataDirectory: firstData);
            var second = await Run(directory, "start", dataDirectory: secondData);
            Assert.Contains("process", first);
            Assert.Equal(first, second);
            Assert.Contains("stopped", await Run(directory, "stop", dataDirectory: secondData));
            Assert.Contains("not running", await Run(directory, "status", dataDirectory: firstData));
        }
        finally
        {
            await Run(directory, "stop", dataDirectory: firstData);
            await Run(directory, "stop", dataDirectory: secondData);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Changing_unix_home_reuses_the_accounts_host()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsFreeBSD())
            return;

        var directory = Directory.CreateTempSubdirectory("cylon-host-test-").FullName;
        var firstHome = Directory.CreateDirectory(Path.Combine(directory, "first")).FullName;
        var secondHome = Directory.CreateDirectory(Path.Combine(directory, "second")).FullName;
        try
        {
            var first = await Run(directory, "start", accountHome: firstHome);
            var second = await Run(directory, "start", accountHome: secondHome);
            Assert.Contains("process", first);
            Assert.Equal(first, second);
            Assert.Contains("stopped", await Run(directory, "stop", accountHome: secondHome));
            Assert.Contains("not running", await Run(directory, "status", accountHome: firstHome));
        }
        finally
        {
            await Run(directory, "stop", accountHome: firstHome);
            await Run(directory, "stop", accountHome: secondHome);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_cancels_a_child_paused_before_ownership()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-host-test-").FullName;
        var launchGate = Path.Combine(directory, "launch");
        var start = Run(directory, "start", expectedExitCode: 1, launchGate: launchGate);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(launchGate + ".paused"))
                await Task.Delay(25, timeout.Token);

            var stop = await Run(directory, "stop");
            await File.WriteAllTextAsync(launchGate + ".released", "");
            Assert.Contains("cancelled", stop);
            Assert.Contains("cancelled", await start);
            Assert.Contains("not running", await Run(directory, "status"));
        }
        finally
        {
            await File.WriteAllTextAsync(launchGate + ".released", "");
            try { await start; }
            finally
            {
                await Run(directory, "stop");
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public async Task Current_client_starts_and_stops_legacy_host()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var host = StartProbe(Path.Combine(directory, "data"), "legacy-host");
        try
        {
            Assert.Equal("ready", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Contains("running", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "stop"));
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, host.ExitCode);
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Legacy_client_stops_current_host()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.Contains("ready", await Run(directory, "start"));
            var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            using var host = Process.GetProcessById(pid);
            using var client = StartProbe(Path.Combine(directory, "data"), "legacy-client");
            await client.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, client.ExitCode);
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Contains("not running", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    private static Process StartProbe(string directory, string mode)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(ProbePath);
        start.ArgumentList.Add(directory);
        start.ArgumentList.Add(mode);
        return Process.Start(start)!;
    }

    [Fact]
    public async Task Start_times_out_when_owner_is_unresponsive_and_recovers_after_owner_exits()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
        var probe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../HostOwnershipProbe/bin", configuration, "net10.0/HostOwnershipProbe.dll"));
        var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(data);
        using var owner = Process.Start(start)!;
        try
        {
            Assert.True(Guid.TryParse(await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)), out _));
            await File.WriteAllTextAsync(Path.Combine(data, "host-endpoint"), "invalid stale endpoint");
            var failure = await Run(directory, "start", expectedExitCode: 1);
            Assert.Contains("did not become ready within 10 seconds", failure);
            Assert.False(owner.HasExited);
            owner.Kill();
            await owner.WaitForExitAsync();
            Assert.Contains("not running", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "start"));
            Assert.Contains("stopped", await Run(directory, "stop"));
        }
        finally
        {
            if (!owner.HasExited) owner.Kill();
            await owner.WaitForExitAsync();
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("status", "unavailable or starting")]
    [InlineData("stop", "did not respond to the shutdown request")]
    public async Task A_locked_host_without_a_published_identity_is_unavailable(string command, string message)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        using var host = StartProbe(data, "unpublished-identity");
        try
        {
            Assert.Equal("ready", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Contains(message, await Run(directory, command, expectedExitCode: 1));
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Status_ignores_a_stale_endpoint_during_startup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        using var staleEndpoint = new TcpListener(IPAddress.Loopback, 0);
        staleEndpoint.Start();
        var port = ((IPEndPoint)staleEndpoint.LocalEndpoint).Port;
        await File.WriteAllTextAsync(Path.Combine(data, "host-endpoint"), port.ToString());
        using var host = StartProbe(data, "delayed-endpoint");
        try
        {
            Assert.Equal("locked", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Contains("unavailable or starting", await Run(directory, "status", expectedExitCode: 1));
            Assert.False(staleEndpoint.Pending(), "Status must only connect to the current owner's endpoint.");
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_waits_for_a_starting_host_to_publish_its_endpoint()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        using var host = StartProbe(data, "delayed-endpoint");
        try
        {
            Assert.Equal("locked", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            var stop = Run(directory, "stop");
            var startupWindow = Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Same(startupWindow, await Task.WhenAny(stop, startupWindow));
            await host.StandardInput.WriteLineAsync();
            await host.StandardInput.FlushAsync();
            Assert.Contains("stopped", await stop);
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, host.ExitCode);
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Start_reaches_its_deadline_when_the_host_sends_an_incomplete_response()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var host = StartProbe(Path.Combine(directory, "data"), "incomplete-status");
        try
        {
            Assert.Equal("ready", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            var timer = Stopwatch.StartNew();
            var failure = await Run(directory, "start", expectedExitCode: 1);
            Assert.Contains("did not become ready within 10 seconds", failure);
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(12), $"Startup took {timer.Elapsed}.");
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            await host.WaitForExitAsync();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Status_succeeds_while_another_client_leaves_a_request_incomplete()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.Contains("ready", await Run(directory, "start"));
            var endpoint = Path.Combine(directory, "data", "host-endpoint");
            var port = int.Parse(await File.ReadAllTextAsync(endpoint));
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using var stream = client.GetStream();
            var partialRequest = " "u8.ToArray();
            await stream.WriteAsync(partialRequest);
            var status = Run(directory, "status");
            while (await Task.WhenAny(status, Task.Delay(200)) != status)
            {
                try { await stream.WriteAsync(partialRequest); }
                catch (IOException) { break; }
            }
            Assert.Contains("host is running", await status);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_remains_responsive_and_stops_during_slow_api_start()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-slow-api-").FullName;
        var wrapper = Path.Combine(directory, "slow-dotnet");
        var marker = Path.Combine(directory, "api-started");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\ntouch '{marker}'\nsleep 30\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        var start = Run(directory, "start", expectedExitCode: 1, apiHost: wrapper);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(marker)) await Task.Delay(25, timeout.Token);
            var watch = Stopwatch.StartNew();
            Assert.Contains("host is running", await Run(Path.GetTempPath(), "status", controlDirectory: Path.Combine(directory, "data")));
            Assert.Contains("API is unavailable", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(Path.GetTempPath(), "stop", dataDirectory: Path.Combine(directory, "data"), controlDirectory: Path.Combine(directory, "data")));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
            await start;
        }
        finally
        {
            try { await start; } catch { }
            await Run(Path.GetTempPath(), "stop", dataDirectory: Path.Combine(directory, "data"), controlDirectory: Path.Combine(directory, "data"));
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_stops_during_api_recovery()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-recovery-stop-").FullName;
        var wrapper = Path.Combine(directory, "dotnet-wrapper");
        var gate = Path.Combine(directory, "pause-recovery");
        var marker = Path.Combine(directory, "recovery-started");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nif [ -f '{gate}' ]; then touch '{marker}'; sleep 30; fi\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        try
        {
            Assert.Contains("API is ready", await Run(directory, "start", apiHost: wrapper));
            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var api = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            await File.WriteAllTextAsync(gate, "");
            api.Kill();
            await api.WaitForExitAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(marker)) await Task.Delay(25, timeout.Token);
            var watch = Stopwatch.StartNew();
            Assert.Contains("stopped", await Run(Path.GetTempPath(), "stop", controlDirectory: Path.Combine(directory, "data")));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
            Assert.False(File.Exists(statePath));
        }
        finally
        {
            await Run(Path.GetTempPath(), "stop", controlDirectory: Path.Combine(directory, "data"));
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_shuts_down_the_shared_api_for_multiple_repositories()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-multiple-api-").FullName;
        var control = Path.Combine(directory, "control");
        var repositories = new[] { Path.Combine(directory, "one"), Path.Combine(directory, "two") };
        try
        {
            foreach (var repository in repositories)
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
                Assert.Contains("API is ready", await Run(repository, "start", controlDirectory: control));
            }
            using var state = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(control, "api", "api-state.json")));
            var pids = new[] { state.RootElement.GetProperty("processId").GetInt32() };
            Assert.All(repositories, repository => Assert.False(Directory.Exists(Path.Combine(repository, ".cylon"))));
            Assert.Contains("stopped", await Run(Path.GetTempPath(), "stop", controlDirectory: control));
            foreach (var pid in pids)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    Assert.True(process.HasExited);
                }
                catch (ArgumentException) { }
            }
        }
        finally
        {
            await Run(Path.GetTempPath(), "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Slow_api_recovery_does_not_block_another_user_host()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-independent-recovery-").FullName;
        var controls = new[] { Path.Combine(directory, "control-one"), Path.Combine(directory, "control-two") };
        var repositories = new[] { Path.Combine(directory, "one"), Path.Combine(directory, "two") };
        var wrapper = Path.Combine(directory, "dotnet-wrapper");
        var gate = Path.Combine(directory, "pause-recovery");
        var marker = Path.Combine(directory, "recovery-started");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nif [ -f '{gate}' ]; then touch '{marker}'; sleep 30; fi\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            foreach (var (repository, index) in repositories.Select((repository, index) => (repository, index)))
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
                Assert.Contains("API is ready", await Run(repository, "start", apiHost: index == 0 ? wrapper : null, controlDirectory: controls[index]));
            }
            var statePaths = controls.Select(control => Path.Combine(control, "api", "api-state.json")).ToArray();
            int ReadPid(string path)
            {
                using var state = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                return state.RootElement.GetProperty("processId").GetInt32();
            }
            var firstPid = ReadPid(statePaths[0]);
            var secondPid = ReadPid(statePaths[1]);
            await File.WriteAllTextAsync(gate, "");
            using (var first = Process.GetProcessById(firstPid)) { first.Kill(); await first.WaitForExitAsync(); }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(marker)) await Task.Delay(25, timeout.Token);
            using (var second = Process.GetProcessById(secondPid)) { second.Kill(); await second.WaitForExitAsync(); }
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try { if (ReadPid(statePaths[1]) != secondPid && (await Run(repositories[1], "status", controlDirectory: controls[1])).Contains("API is running")) break; }
                catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException) { }
            }
            Assert.Contains("API is running", await Run(repositories[1], "status", controlDirectory: controls[1]));
        }
        finally
        {
            foreach (var control in controls) await Run(Path.GetTempPath(), "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_reports_failure_when_an_api_cannot_stop()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-stop-failure-").FullName;
        var control = Path.Combine(directory, "control");
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        var path = Path.Combine(control, "api", "api-state.json");
        string? original = null;
        try
        {
            Assert.Contains("API is ready", await Run(directory, "start", controlDirectory: control));
            original = await File.ReadAllTextAsync(path);
            var state = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            state["address"] = "http://127.0.0.1:1";
            await File.WriteAllTextAsync(path, state.ToJsonString());
            var result = await Run(Path.GetTempPath(), "stop", expectedExitCode: 1, controlDirectory: control);
            Assert.Contains("could not stop", result, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (original is not null && File.Exists(path)) await File.WriteAllTextAsync(path, original);
            await Run(directory, "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_reports_timeout_when_an_api_does_not_exit()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-stop-timeout-").FullName;
        var control = Path.Combine(directory, "control");
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var cancellation = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream);
                    var request = await reader.ReadLineAsync(cancellation.Token);
                    string? line;
                    do { line = await reader.ReadLineAsync(cancellation.Token); } while (!string.IsNullOrEmpty(line));
                    var status = request!.StartsWith("POST ", StringComparison.Ordinal) ? "202 Accepted" : "200 OK";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellation.Token);
                }
            }
            catch (OperationCanceledException) { }
        });
        var path = Path.Combine(control, "api", "api-state.json");
        string? original = null;
        try
        {
            Assert.Contains("API is ready", await Run(directory, "start", controlDirectory: control));
            original = await File.ReadAllTextAsync(path);
            var state = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            state["address"] = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            await File.WriteAllTextAsync(path, state.ToJsonString());
            var watch = Stopwatch.StartNew();
            var result = await Run(Path.GetTempPath(), "stop", expectedExitCode: 1, controlDirectory: control);
            Assert.Contains("could not stop", result, StringComparison.OrdinalIgnoreCase);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
            Assert.True(File.Exists(path));
        }
        finally
        {
            cancellation.Cancel();
            await server;
            if (original is not null && File.Exists(path)) await File.WriteAllTextAsync(path, original);
            await Run(directory, "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Stop_shuts_down_the_host_when_its_repository_is_unavailable()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-missing-repository-").FullName;
        var repository = Path.Combine(directory, "repository");
        var moved = Path.Combine(directory, "moved");
        var control = Path.Combine(directory, "control");
        Directory.CreateDirectory(repository);
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = repository,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        try
        {
            Assert.Contains("API is ready", await Run(repository, "start", controlDirectory: control));
            Directory.Move(repository, moved);
            var result = await Run(Path.GetTempPath(), "stop", controlDirectory: control);
            Assert.Contains("stopped", result, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(moved)) await Run(moved, "stop", controlDirectory: control);
            else await Run(repository, "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_recovers_api_after_initial_readiness_failure()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-late-readiness-").FullName;
        var release = Path.Combine(directory, "ready");
        var wrapper = Path.Combine(directory, "fake-dotnet");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nexport CYLON_TEST_FAKE_RELEASE='{release}'\nexec dotnet '{ProbePath}' --fake-api\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            ArgumentList = { "init", "--quiet" },
            RedirectStandardError = true
        })!;
        await git.WaitForExitAsync();
        Assert.Equal(0, git.ExitCode);
        try
        {
            Assert.Contains("health", await Run(directory, "start", expectedExitCode: 1, apiHost: wrapper), StringComparison.OrdinalIgnoreCase);
            var hostPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var initial = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            var apiPid = initial.RootElement.GetProperty("processId").GetInt32();
            await File.WriteAllTextAsync(release, "");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try { if ((await Run(directory, "status")).Contains("API is running")) break; }
                catch (Xunit.Sdk.XunitException) { }
            }
            using (var api = Process.GetProcessById(apiPid)) { api.Kill(); await api.WaitForExitAsync(); }
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try
                {
                    using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
                    if (state.RootElement.GetProperty("processId").GetInt32() != apiPid
                        && (await Run(directory, "status")).Contains("API is running")) break;
                }
                catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or Xunit.Sdk.XunitException) { }
            }
            Assert.Equal(hostPid, int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"))));
        }
        finally
        {
            await File.WriteAllTextAsync(release, "");
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_does_not_adopt_a_replacement_during_start(bool failedInitialStart)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-start-replacement-").FullName;
        var originalRepository = Path.Combine(directory, "original");
        var replacementRepository = Path.Combine(directory, "replacement");
        var originalControl = Path.Combine(directory, "original-control");
        var replacementControl = Path.Combine(directory, "replacement-control");
        var originalStatePath = Path.Combine(originalControl, "api", "api-state.json");
        var gate = Path.Combine(directory, "capture-gate");
        string? originalState = null;
        Task<string>? start = null;
        try
        {
            foreach (var repository in new[] { originalRepository, replacementRepository })
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
            }
            Assert.Contains("API is ready", await Run(replacementRepository, "start", controlDirectory: replacementControl));
            var replacementState = await File.ReadAllTextAsync(Path.Combine(replacementControl, "api", "api-state.json"));
            using var replacementDocument = System.Text.Json.JsonDocument.Parse(replacementState);
            using var replacement = Process.GetProcessById(replacementDocument.RootElement.GetProperty("processId").GetInt32());
            if (failedInitialStart)
            {
                if (!OperatingSystem.IsLinux()) return;
                var wrapper = Path.Combine(directory, "failed-dotnet");
                await File.WriteAllTextAsync(wrapper, "#!/bin/sh\nexit 1\n");
                File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await Run(originalRepository, "start", expectedExitCode: 1, controlDirectory: originalControl, apiHost: wrapper);
                Assert.False(File.Exists(originalStatePath));
            }
            else
            {
                start = Run(originalRepository, "start", controlDirectory: originalControl, apiStartGate: gate);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!File.Exists(gate + ".paused")) await Task.Delay(25, timeout.Token);
                originalState = await File.ReadAllTextAsync(originalStatePath);
            }
            await File.WriteAllTextAsync(originalStatePath, replacementState);
            await File.WriteAllTextAsync(gate + ".released", "");
            if (start is not null) await start;
            var stop = await Run(Path.GetTempPath(), "stop", expectedExitCode: failedInitialStart ? 0 : 1, controlDirectory: originalControl);
            Assert.Contains(failedInitialStart ? "stopped" : "still running", stop, StringComparison.OrdinalIgnoreCase);
            Assert.False(replacement.HasExited);
            Assert.Contains("API is running", await Run(replacementRepository, "status", controlDirectory: replacementControl));
        }
        finally
        {
            await File.WriteAllTextAsync(gate + ".released", "");
            if (start is not null) { try { await start; } catch { } }
            if (originalState is not null && File.Exists(originalStatePath)) await File.WriteAllTextAsync(originalStatePath, originalState);
            else if (File.Exists(originalStatePath)) File.Delete(originalStatePath);
            await Run(originalRepository, "stop", controlDirectory: originalControl);
            await Run(replacementRepository, "stop", controlDirectory: replacementControl);
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Stop_does_not_shutdown_a_replacement_api(bool originalExited, bool sameProcessFields, bool observedReplacement)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-replaced-api-").FullName;
        var originalRepository = Path.Combine(directory, "original");
        var replacementRepository = Path.Combine(directory, "replacement");
        var originalControl = Path.Combine(directory, "original-control");
        var replacementControl = Path.Combine(directory, "replacement-control");
        var originalStatePath = Path.Combine(originalControl, "api", "api-state.json");
        var replacementStatePath = Path.Combine(replacementControl, "api", "api-state.json");
        string? originalState = null;
        try
        {
            foreach (var repository in new[] { originalRepository, replacementRepository })
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
            }
            Assert.Contains("API is ready", await Run(originalRepository, "start", controlDirectory: originalControl));
            Assert.Contains("API is ready", await Run(replacementRepository, "start", controlDirectory: replacementControl));
            originalState = await File.ReadAllTextAsync(originalStatePath);
            using var originalDocument = System.Text.Json.JsonDocument.Parse(originalState);
            using var original = Process.GetProcessById(originalDocument.RootElement.GetProperty("processId").GetInt32());
            var replacementState = await File.ReadAllTextAsync(replacementStatePath);
            using var state = System.Text.Json.JsonDocument.Parse(replacementState);
            using var replacement = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            var lockPath = Path.Combine(originalControl, "api", "api-start.lock");
            using (var gate = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (originalExited) { original.Kill(); await original.WaitForExitAsync(); }
                if (sameProcessFields)
                {
                    var redirected = System.Text.Json.Nodes.JsonNode.Parse(replacementState)!;
                    foreach (var key in new[] { "processId", "processStartTime", "processNamespace" })
                        redirected[key] = System.Text.Json.Nodes.JsonNode.Parse(originalState)![key]?.DeepClone();
                    replacementState = redirected.ToJsonString();
                }
                await File.WriteAllTextAsync(originalStatePath, replacementState);
                if (observedReplacement)
                {
                    gate.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
                var stop = Run(Path.GetTempPath(), "stop", expectedExitCode: originalExited ? 0 : 1, controlDirectory: originalControl);
                await Task.Delay(500);
                gate.Dispose();
                Assert.Contains(originalExited ? "stopped" : "still running", await stop, StringComparison.OrdinalIgnoreCase);
            }
            Assert.False(replacement.HasExited);
            Assert.Contains("API is running", await Run(replacementRepository, "status", controlDirectory: replacementControl));
        }
        finally
        {
            if (originalState is not null && File.Exists(originalStatePath)) await File.WriteAllTextAsync(originalStatePath, originalState);
            await Run(originalRepository, "stop", controlDirectory: originalControl);
            await Run(replacementRepository, "stop", controlDirectory: replacementControl);
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repeat_start_does_not_adopt_a_replacement_api(bool useSubdirectory)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-repeat-replacement-").FullName;
        var originalRepository = Path.Combine(directory, "original");
        var replacementRepository = Path.Combine(directory, "replacement");
        var originalControl = Path.Combine(directory, "original-control");
        var replacementControl = Path.Combine(directory, "replacement-control");
        var originalStatePath = Path.Combine(originalControl, "api", "api-state.json");
        string? originalState = null;
        try
        {
            foreach (var repository in new[] { originalRepository, replacementRepository })
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
            }
            Assert.Contains("API is ready", await Run(originalRepository, "start", controlDirectory: originalControl));
            Assert.Contains("API is ready", await Run(replacementRepository, "start", controlDirectory: replacementControl));
            originalState = await File.ReadAllTextAsync(originalStatePath);
            var replacementState = await File.ReadAllTextAsync(Path.Combine(replacementControl, "api", "api-state.json"));
            using var replacementDocument = System.Text.Json.JsonDocument.Parse(replacementState);
            using var replacement = Process.GetProcessById(replacementDocument.RootElement.GetProperty("processId").GetInt32());
            await File.WriteAllTextAsync(originalStatePath, replacementState);
            var startDirectory = useSubdirectory ? Directory.CreateDirectory(Path.Combine(originalRepository, "subdirectory")).FullName : originalRepository;
            Assert.Contains("changed", await Run(startDirectory, "start", expectedExitCode: 1, controlDirectory: originalControl));
            Assert.Contains("still running", await Run(Path.GetTempPath(), "stop", expectedExitCode: 1, controlDirectory: originalControl));
            Assert.False(replacement.HasExited);
            Assert.Contains("API is running", await Run(replacementRepository, "status", controlDirectory: replacementControl));
        }
        finally
        {
            if (originalState is not null && File.Exists(originalStatePath)) await File.WriteAllTextAsync(originalStatePath, originalState);
            try { await Run(originalRepository, "stop", controlDirectory: originalControl); }
            catch (Xunit.Sdk.XunitException) { await Run(originalRepository, "stop", controlDirectory: originalControl); }
            await Run(replacementRepository, "stop", controlDirectory: replacementControl);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Linked_worktrees_share_one_delayed_recovery_loop()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-worktree-retry-").FullName;
        var main = Directory.CreateDirectory(Path.Combine(directory, "main")).FullName;
        var linked = Path.Combine(directory, "linked");
        var control = Path.Combine(directory, "control");
        var wrapper = Path.Combine(directory, "dotnet-wrapper");
        var fail = Path.Combine(directory, "fail");
        var attempts = Path.Combine(directory, "attempts");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nif [ -f '{fail}' ]; then date +%s%N >> '{attempts}'; exit 1; fi\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        async Task Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = main, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var git = Process.Start(start)!;
            var error = await git.StandardError.ReadToEndAsync();
            await git.WaitForExitAsync();
            Assert.True(git.ExitCode == 0, error);
        }
        try
        {
            await Git("init", "--quiet");
            await Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-m", "initial", "--quiet");
            await Git("worktree", "add", "--quiet", "-b", "linked", linked);
            await Run(main, "start", apiHost: wrapper, controlDirectory: control);
            await Run(linked, "start", controlDirectory: control);
            var statePath = Path.Combine(control, "api", "api-state.json");
            using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var api = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            await File.WriteAllTextAsync(fail, "");
            api.Kill();
            await api.WaitForExitAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(attempts) || (await File.ReadAllLinesAsync(attempts, timeout.Token)).Length < 3)
                await Task.Delay(100, timeout.Token);
            var timestamps = (await File.ReadAllLinesAsync(attempts, timeout.Token)).Select(long.Parse).ToArray();
            Assert.True(timestamps[2] - timestamps[0] >= 1_800_000_000L, "Recovery attempts must retain their delay across worktrees.");
            await Task.Delay(1500, timeout.Token);
            Assert.Equal(3, (await File.ReadAllLinesAsync(attempts, timeout.Token)).Length);
        }
        finally
        {
            await Run(main, "stop", controlDirectory: control);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Service_stop_accepts_an_exited_api_and_prevents_recovery()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-stop-exited-").FullName;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            await Run(directory, "start");
            var hostPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var api = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            Task<string> stop;
            FileStream gate;
            using var gateTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                try { gate = new FileStream(Path.Combine(directory, "data", "api", "api-start.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); break; }
                catch (IOException) { await Task.Delay(50, gateTimeout.Token); }
            }
            using (gate)
            {
                api.Kill();
                await api.WaitForExitAsync();
                stop = Run(directory, "service stop api");
                await Task.Delay(200);
            }
            Assert.Contains("stopped", await stop);
            await Task.Delay(2500);
            Assert.Contains("API is stopped", await Run(directory, "status"));
            Assert.Equal(hostPid, int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"))));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Service_stop_rejects_a_healthy_replacement_after_the_tracked_api_exits()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-service-replacement-").FullName;
        var originalRepository = Path.Combine(directory, "original");
        var replacementRepository = Path.Combine(directory, "replacement");
        var originalControl = Path.Combine(directory, "original-control");
        var replacementControl = Path.Combine(directory, "replacement-control");
        var statePath = Path.Combine(originalControl, "api", "api-state.json");
        string? originalState = null;
        try
        {
            foreach (var repository in new[] { originalRepository, replacementRepository })
            {
                Directory.CreateDirectory(repository);
                using var git = Process.Start(new ProcessStartInfo("git")
                {
                    WorkingDirectory = repository,
                    ArgumentList = { "init", "--quiet" },
                    RedirectStandardError = true
                })!;
                await git.WaitForExitAsync();
                Assert.Equal(0, git.ExitCode);
            }
            await Run(originalRepository, "start", controlDirectory: originalControl);
            await Run(replacementRepository, "start", controlDirectory: replacementControl);
            originalState = await File.ReadAllTextAsync(statePath);
            using var state = System.Text.Json.JsonDocument.Parse(originalState);
            using var original = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            using var replacementState = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(replacementControl, "api", "api-state.json")));
            using var replacement = Process.GetProcessById(replacementState.RootElement.GetProperty("processId").GetInt32());
            using (var gate = new FileStream(Path.Combine(originalControl, "api", "api-start.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                original.Kill();
                await original.WaitForExitAsync();
                await File.WriteAllTextAsync(statePath, replacementState.RootElement.GetRawText());
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!(await Run(originalRepository, "status", controlDirectory: originalControl)).Contains("API most recent failure"))
                await Task.Delay(100, timeout.Token);
            Assert.Contains("not stopped", await Run(originalRepository, "service stop api", expectedExitCode: 1, controlDirectory: originalControl));
            Assert.False(replacement.HasExited);
        }
        finally
        {
            if (originalState is not null && File.Exists(statePath)) await File.WriteAllTextAsync(statePath, originalState);
            await Run(originalRepository, "stop", controlDirectory: originalControl);
            await Run(replacementRepository, "stop", controlDirectory: replacementControl);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Status_with_a_legacy_host_and_initialized_repository_succeeds()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-legacy-status-").FullName;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            var legacy = Directory.CreateDirectory(Path.Combine(directory, ".cylon")).FullName;
            await File.WriteAllTextAsync(Path.Combine(legacy, "work-items.sqlite"), "legacy data");
            using var host = StartProbe(Path.Combine(directory, "data"), "legacy-host");
            Assert.Equal("ready", await host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Contains("host is running", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "stop"));
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("legacy data", await File.ReadAllTextAsync(Path.Combine(legacy, "work-items.sqlite")));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Concurrent_service_restarts_leave_one_api_and_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-concurrent-service-").FullName;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("API is ready", await Run(directory, "start"));
            var hostPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Run(directory, "service restart api")));
            Assert.All(results, result => Assert.Contains("ready", result));
            Assert.Equal(hostPid, int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"))));
            Assert.Contains("API is running", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Failed_api_recovery_stops_after_three_delayed_attempts_and_reports_failure()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-retry-service-").FullName;
        var wrapper = Path.Combine(directory, "dotnet-wrapper");
        var fail = Path.Combine(directory, "fail");
        var attempts = Path.Combine(directory, "attempts");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nif [ -f '{fail}' ]; then echo attempt >> '{attempts}'; exit 1; fi\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("API is ready", await Run(directory, "start", apiHost: wrapper));
            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            using var api = Process.GetProcessById(state.RootElement.GetProperty("processId").GetInt32());
            await File.WriteAllTextAsync(fail, "");
            var recoveryTime = Stopwatch.StartNew();
            api.Kill();
            await api.WaitForExitAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(attempts) || (await File.ReadAllLinesAsync(attempts, timeout.Token)).Length < 3)
                await Task.Delay(100, timeout.Token);
            Assert.True(recoveryTime.Elapsed >= TimeSpan.FromSeconds(2));
            await Task.Delay(2500, timeout.Token);
            Assert.Equal(3, (await File.ReadAllLinesAsync(attempts, timeout.Token)).Length);
            Assert.Contains("API most recent failure", await Run(directory, "status"));
            Assert.Contains("stopped", await Run(directory, "service stop api"));
            var stoppedStatus = await Run(directory, "status");
            Assert.Contains("API is stopped", stoppedStatus);
            Assert.Contains("API most recent failure", stoppedStatus);
            File.Delete(fail);
            Assert.Contains("ready", await Run(directory, "service restart api"));
            using var restarted = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            var restartedPid = restarted.RootElement.GetProperty("processId").GetInt32();
            using var restartedApi = Process.GetProcessById(restartedPid);
            restartedApi.Kill();
            await restartedApi.WaitForExitAsync();
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try
                {
                    using var recovered = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath, timeout.Token));
                    if (recovered.RootElement.GetProperty("processId").GetInt32() != restartedPid
                        && (await Run(directory, "status")).Contains("API is running")) break;
                }
                catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or Xunit.Sdk.XunitException) { }
            }
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Status_reports_an_api_bind_conflict_and_unavailable_service()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("cylon-bind-conflict-").FullName;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var wrapper = Path.Combine(directory, "dotnet-wrapper");
        await File.WriteAllTextAsync(wrapper, $"#!/bin/sh\nexport urls=http://127.0.0.1:{port}\nexec dotnet \"$@\"\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("failed", await Run(directory, "start", expectedExitCode: 1, apiHost: wrapper));
            var status = await Run(directory, "status");
            Assert.Contains("API is unavailable", status);
            Assert.Contains("API most recent failure", status);
            Assert.Contains($"127.0.0.1:{port}", status);
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Service_stop_and_restart_preserve_the_host()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-service-").FullName;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("API is ready", await Run(directory, "start"));
            var hostPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            Assert.Contains("stopped", await Run(directory, "service stop api"));
            Assert.Contains("stopped", await Run(directory, "service stop api"));
            await Task.Delay(1500);
            Assert.Contains("API is stopped", await Run(directory, "status"));
            Assert.Contains("ready", await Run(directory, "service restart api"));
            Assert.Equal(hostPid, int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"))));
            Assert.Contains("API is running", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Host_recovers_an_exited_api_without_restarting()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-supervision-").FullName;
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("API is ready", await Run(directory, "start"));
            var hostPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid")));
            var statePath = Path.Combine(directory, "data", "api", "api-state.json");
            using var firstState = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
            var apiPid = firstState.RootElement.GetProperty("processId").GetInt32();
            using var api = Process.GetProcessById(apiPid);
            api.Kill();
            await api.WaitForExitAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try
                {
                    using var state = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statePath, timeout.Token));
                    if (state.RootElement.GetProperty("processId").GetInt32() != apiPid
                        && (await Run(directory, "status")).Contains("API is running"))
                        break;
                }
                catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or Xunit.Sdk.XunitException) { }
            }
            Assert.Equal(hostPid, int.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "data", "host-pid"))));
            Assert.Contains("API most recent failure", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Git_checkout_reports_host_state_before_and_after_repository_initialization()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                ArgumentList = { "init", "--quiet" },
                RedirectStandardError = true
            })!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            Assert.Contains("host is not running", await Run(directory, "status"));
            Assert.Contains("host is not running", await Run(directory, "stop"));
            var start = await Run(directory, "start");
            Assert.Contains("Cylon API is ready at 'http", start);
            Assert.Contains("host is running", await Run(directory, "status"));
            await Run(directory, "stop");
            Assert.Contains("host is not running", await Run(directory, "status"));
        }
        finally
        {
            await Run(directory, "stop");
            Directory.Delete(directory, true);
        }
    }

    internal static string ProbePath
    {
        get
        {
            var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "../../../../HostOwnershipProbe/bin", configuration, "net10.0/HostOwnershipProbe.dll"));
        }
    }

    private static async Task<string> GitOutput(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }

    private static async Task WaitForCollector(string directory)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        string status;
        do
        {
            status = await Run(directory, "status");
            if (status.Contains("Collector is running")) return;
            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);

        Assert.Fail($"Collector did not start. Last status:\n{status}");
    }

    private static async Task<string> Run(string directory, string command, int expectedExitCode = 0,
        string? dataDirectory = null, string? launchGate = null, string? accountHome = null,
        string? apiHost = null, string? controlDirectory = null, string? apiStartGate = null, int? centralPort = null, string? gitDirectory = null, int? writerPort = null, bool? collectTelemetry = null, string? retentionDays = null, string? cleanupSeconds = null, string? certificateAccessGate = null)
    {
        if (command == "start" || command.StartsWith("service restart", StringComparison.Ordinal))
        {
            var telemetryConfig = Path.Combine(dataDirectory ?? Path.Combine(directory, "data"), "telemetry", "config.json");
            var enabled = collectTelemetry == true;
            if (!enabled && File.Exists(telemetryConfig))
            {
                try
                {
                    using var config = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(telemetryConfig));
                    enabled = config.RootElement.TryGetProperty("enabled", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.True;
                }
                catch (System.Text.Json.JsonException) { }
            }
            if (enabled) await PrepareCollector();
        }
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(ProbePath);
        foreach (var argument in command.Split(' ')) start.ArgumentList.Add(argument);
        start.Environment["CYLON_TEST_USER_CONTROL"] = controlDirectory ?? Path.Combine(directory, "data");
        if (certificateAccessGate is not null) start.Environment["CYLON_TEST_CERTIFICATE_ACCESS_DENIED_FILE"] = certificateAccessGate;
        if (centralPort is not null) start.Environment["CYLON_API_PORT"] = centralPort.Value.ToString();
        if (collectTelemetry is not null) start.Environment["CYLON_TELEMETRY_ENABLED"] = collectTelemetry.Value.ToString();
        if (writerPort is not null) start.Environment["CYLON_TELEMETRY_STORAGE_PORT"] = writerPort.Value.ToString();
        if (retentionDays is not null) start.Environment["CYLON_TELEMETRY_RETENTION_DAYS"] = retentionDays;
        if (cleanupSeconds is not null) start.Environment["CYLON_TELEMETRY_CLEANUP_SECONDS"] = cleanupSeconds;
        if (gitDirectory is not null) start.Environment["PATH"] = gitDirectory + Path.PathSeparator + start.Environment["PATH"];
        if (apiHost is not null)
        {
            start.Environment["DOTNET_HOST_PATH"] = apiHost;
            start.Environment["CYLON_TEST_HOST_API_RUNTIME"] = apiHost;
        }
        if (apiStartGate is not null) start.Environment["CYLON_TEST_API_START_GATE"] = apiStartGate;
        start.Environment["CYLON_HOME"] = dataDirectory ?? Path.Combine(directory, "data");
        if (launchGate is not null)
            start.Environment["CYLON_TEST_LAUNCH_GATE"] = launchGate;
        if (accountHome is not null)
        {
            start.Environment["HOME"] = accountHome;
            start.Environment["CYLON_TEST_ACCOUNT_CONTROL"] = "1";
        }
        using var process = Process.Start(start)!;
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == expectedExitCode, error);
            return output + error;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    private static readonly Lazy<Task> CollectorPreparation = new(PrepareCollectorOnce);

    private static Task PrepareCollector() => CollectorPreparation.Value;

    private static async Task PrepareCollectorOnce()
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;

        var probeDirectory = Path.GetDirectoryName(ProbePath)!;
        var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
        var preparation = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../CollectorPreparation/bin", configuration, "net10.0/CollectorPreparation.dll"));
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(preparation);
        start.ArgumentList.Add(probeDirectory);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"Collector test setup failed: {await error}{await output}");
    }
}
