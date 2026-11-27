using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;

namespace Cylon.Cli;

internal sealed class TelemetryStorageService(string dataDirectory) : IDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly string? configuredPort = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_STORAGE_PORT");
    private string? configuredCollection = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_ENABLED");
    private Process? process;
    private Process? collector;
    private int receiverPort = 4318;
    private int operations;
    private string? failure;
    private bool administrativelyStopped;
    private bool unavailable;
    private long retryAfter;

    private bool CollectionEnabled => bool.TryParse(configuredCollection, out var enabled) && enabled;

    private Uri Endpoint
    {
        get
        {
            var port = 5281;
            if (configuredPort is not null && (!int.TryParse(configuredPort, out port) || port is < 1 or > 65535))
                throw new InvalidOperationException("CYLON_TELEMETRY_STORAGE_PORT must be a port from 1 through 65535.");
            return new Uri($"http://127.0.0.1:{port}");
        }
    }

    public async Task<string> Status(CancellationToken cancellationToken)
    {
        if (!await gate.WaitAsync(0, cancellationToken))
            return "Telemetry storage is starting or stopping.";
        try
        {
            var status = administrativelyStopped ? "Telemetry storage is stopped."
                : process is { HasExited: false } ? $"Telemetry storage is running at '{Endpoint}' ({(CollectionEnabled ? "collection" : "inspection")})."
                : unavailable || CollectionEnabled ? "Telemetry storage is unavailable." : "Telemetry storage is idle.";
            var collectorStatus = collector is { HasExited: false }
                ? $"Collector is running at 'https://127.0.0.1:{receiverPort}'."
                : CollectionEnabled ? "Collector is unavailable." : "Collector is disabled.";
            return failure is null ? $"{status}\n{collectorStatus}" : $"{status}\n{collectorStatus}\nTelemetry most recent failure: {failure}";
        }
        finally { gate.Release(); }
    }

    public async Task ServeLease(NetworkStream stream, Guid identity, CancellationToken stopping)
    {
        var leased = false;
        try
        {
            await gate.WaitAsync(stopping);
            try
            {
                if (!administrativelyStopped && await EnsureStorage(stopping))
                {
                    operations++;
                    leased = true;
                }
            }
            finally { gate.Release(); }

            var response = leased ? $"{identity:D} {Endpoint.AbsoluteUri}\n" : $"{identity:D} unavailable\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), stopping);
            if (!leased) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var reader = new StreamReader(stream, leaveOpen: true);
            await reader.ReadLineAsync(timeout.Token);
        }
        finally
        {
            if (leased)
            {
                await gate.WaitAsync();
                try
                {
                    operations--;
                    if (operations == 0 && !CollectionEnabled && !stopping.IsCancellationRequested)
                        await StopStorage();
                }
                finally { gate.Release(); }
            }
        }
    }

    public async Task Supervise(CancellationToken stopping)
    {
        try
        {
            LoadConfiguration();
            _ = Endpoint;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException or UnauthorizedAccessException)
        {
            configuredCollection = null;
            RecordFailure($"Invalid telemetry configuration: {exception.Message}");
        }

        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await gate.WaitAsync(stopping);
                try
                {
                    if (!administrativelyStopped && CollectionEnabled && await EnsureStorage(stopping))
                        await EnsureCollector(stopping);
                }
                finally { gate.Release(); }
                await Task.Delay(RetryDelay, stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    private void LoadConfiguration()
    {
        var value = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_ENABLED");
        var newReceiverPort = 4318;
        var path = Path.Combine(dataDirectory, "telemetry", "config.json");
        if (File.Exists(path))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path));
            if (config.RootElement.TryGetProperty("receiverPort", out var port) &&
                (!port.TryGetInt32(out newReceiverPort) || newReceiverPort is < 1 or > 65535))
                throw new InvalidOperationException("Telemetry receiverPort must be a port from 1 through 65535.");
            if (config.RootElement.TryGetProperty("enabled", out var enabled))
                value = enabled.ValueKind switch
                {
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => throw new InvalidOperationException("Telemetry enabled must be true or false.")
                };
        }
        if (value is not null && !bool.TryParse(value, out _))
            throw new InvalidOperationException("CYLON_TELEMETRY_ENABLED must be true or false.");
        configuredCollection = value;
        receiverPort = newReceiverPort;
    }

    private async Task EnsureCollector(CancellationToken stopping)
    {
        if (collector is { HasExited: false })
        {
            var currentCertificate = Path.Combine(dataDirectory, "telemetry", "collector.crt");
            try
            {
                using var current = X509CertificateLoader.LoadCertificateFromFile(currentCertificate);
                if (current.NotAfter >= DateTime.UtcNow.AddDays(30)) return;
                await StopCollector();
            }
            catch (Exception exception) when (exception is IOException or CryptographicException)
            {
                await StopCollector();
            }
        }
        else if (collector is not null)
            RecordFailure($"The Collector exited unexpectedly with code {collector.ExitCode}.");
        collector?.Dispose();
        collector = null;
        try
        {
            var platform = OperatingSystem.IsWindows() ? "windows-amd64" : OperatingSystem.IsLinux() ? "linux-amd64" : "unsupported";
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new InvalidOperationException("The bundled Collector supports x64 only.");
            var executable = Path.Combine(AppContext.BaseDirectory, "collector", platform, OperatingSystem.IsWindows() ? "otelcol.exe" : "otelcol");
            if (!File.Exists(executable)) throw new InvalidOperationException("The bundled Collector is missing.");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
            var directory = Path.Combine(dataDirectory, "telemetry");
            Directory.CreateDirectory(directory);
            var certificate = Path.Combine(directory, "collector.crt");
            var key = Path.Combine(directory, "collector.key");
            if (!File.Exists(certificate) || !File.Exists(key) || X509CertificateLoader.LoadCertificateFromFile(certificate).NotAfter < DateTime.UtcNow.AddDays(30))
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddIpAddress(IPAddress.Loopback);
                request.CertificateExtensions.Add(san.Build());
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
                using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
                var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var output = new StreamWriter(new FileStream(key, options)))
                    output.Write(rsa.ExportPkcs8PrivateKeyPem());
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.WriteAllText(certificate, generated.ExportCertificatePem());
            }
            var config = Path.Combine(directory, "collector.yaml");
            static string Quote(string value) => JsonSerializer.Serialize(value);
            var yaml = $"""
receivers:
  otlp:
    protocols:
      http:
        endpoint: 127.0.0.1:{receiverPort}
        tls:
          cert_file: {Quote(certificate)}
          key_file: {Quote(key)}
processors:
  memory_limiter:
    check_interval: 1s
    limit_mib: 128
    spike_limit_mib: 32
exporters:
  otlp_http:
    endpoint: {Quote(Endpoint.AbsoluteUri.TrimEnd('/'))}
    compression: none
    timeout: 5s
    sending_queue:
      enabled: true
      num_consumers: 1
      sizer: bytes
      queue_size: 16777216
      batch:
        min_size: 65536
        max_size: 1048576
        flush_timeout: 200ms
    retry_on_failure:
      enabled: true
      max_elapsed_time: 30s
service:
  telemetry:
    metrics:
      level: none
  pipelines:
    traces:
      receivers: [otlp]
      processors: [memory_limiter]
      exporters: [otlp_http]
""";
            File.WriteAllText(config, yaml);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("--config");
            start.ArgumentList.Add(config);
            collector = Process.Start(start) ?? throw new InvalidOperationException("Could not start Collector.");
            collector.BeginOutputReadLine();
            collector.BeginErrorReadLine();
            await Task.Delay(500, stopping);
            if (collector.HasExited) throw new InvalidOperationException($"Collector exited with code {collector.ExitCode}.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or Win32Exception)
        {
            RecordFailure($"Collector could not start at 'https://127.0.0.1:{receiverPort}': {exception.Message}");
            collector?.Dispose();
            collector = null;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    private async Task StopCollector()
    {
        if (collector is null) return;
        try
        {
            if (!collector.HasExited)
            {
                if (OperatingSystem.IsLinux()) kill(collector.Id, 15);
                else collector.Kill(entireProcessTree: true);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await collector.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!collector.HasExited) collector.Kill(entireProcessTree: true);
                RecordFailure("Collector did not drain within five seconds.");
            }
        }
        finally { collector.Dispose(); collector = null; }
    }

    private async Task<bool> EnsureStorage(CancellationToken stopping)
    {
        if (process is { HasExited: false }) return true;
        if (process is not null)
        {
            process.Dispose();
            process = null;
            RecordFailure("The telemetry storage process exited unexpectedly.");
        }
        if (Environment.TickCount64 < retryAfter) return false;

        Uri? endpoint = null;
        try
        {
            endpoint = Endpoint;
            var assembly = Path.Combine(AppContext.BaseDirectory, "telemetry", "Cylon.Telemetry.dll");
            if (!File.Exists(assembly))
                throw new InvalidOperationException("The bundled Cylon telemetry storage program is missing.");
            var readyProof = Guid.NewGuid().ToString("N");
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(assembly)!,
                RedirectStandardInput = true
            };
            start.ArgumentList.Add(assembly);
            start.Environment["ASPNETCORE_URLS"] = endpoint.AbsoluteUri;
            start.Environment["urls"] = endpoint.AbsoluteUri;
            start.Environment["Telemetry__DatabasePath"] = Path.Combine(dataDirectory, "telemetry", "traces.sqlite");
            start.Environment["Telemetry__InspectionOnly"] = CollectionEnabled ? "false" : "true";
            start.Environment["Telemetry__HostReadyProof"] = readyProof;
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start telemetry storage.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (!process.HasExited)
            {
                timeout.Token.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "/health"));
                try
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    attempt.CancelAfter(TimeSpan.FromMilliseconds(300));
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                    if (response.IsSuccessStatusCode && response.Headers.TryGetValues("X-Cylon-Telemetry-Ready", out var values)
                        && values.SequenceEqual([readyProof]))
                    {
                        unavailable = false;
                        return true;
                    }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
                await Task.Delay(50, timeout.Token);
            }
            throw new InvalidOperationException($"The process exited with code {process.ExitCode}.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException or OperationCanceledException)
        {
            RecordFailure($"Telemetry storage could not start at '{endpoint}': {exception.Message}");
            await StopStorage();
            return false;
        }
    }

    private void RecordFailure(string message)
    {
        failure = message;
        unavailable = true;
        retryAfter = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
    }

    public async Task<string> Control(bool restart, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            administrativelyStopped = true;
            await StopCollector();
            if (await StopStorage() is { } error) throw new ApiStartException(error);
            if (!restart) return "Telemetry storage stopped.";

            try { LoadConfiguration(); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException or UnauthorizedAccessException)
            {
                RecordFailure($"Invalid telemetry configuration: {exception.Message}");
                throw new ApiStartException(failure!);
            }
            administrativelyStopped = false;
            retryAfter = 0;
            if (!CollectionEnabled) return "Telemetry storage is ready to start on demand.";
            if (!await EnsureStorage(cancellationToken))
                throw new ApiStartException(failure ?? "Telemetry storage is unavailable.");
            await EnsureCollector(cancellationToken);
            if (collector is not { HasExited: false })
                throw new ApiStartException(failure ?? "Collector is unavailable.");
            return $"Telemetry storage is ready at '{Endpoint}'.";
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Stop(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try { await StopCollector(); return await StopStorage(); }
        finally { gate.Release(); }
    }

    private async Task<string?> StopStorage()
    {
        if (process is null) return null;
        try
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await process.WaitForExitAsync(timeout.Token);
            return null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            const string message = "Telemetry storage did not drain within six seconds.";
            RecordFailure(message);
            return message;
        }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    public void Dispose()
    {
        collector?.Dispose();
        process?.Dispose();
        client.Dispose();
    }
}
