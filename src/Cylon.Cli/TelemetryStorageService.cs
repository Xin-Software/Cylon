using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Reflection;

namespace Cylon.Cli;

internal sealed class TelemetryStorageService(string dataDirectory) : IDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly string? configuredPort = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_STORAGE_PORT");
    private readonly string? configuredSoftLimit = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_SOFT_LIMIT_BYTES");
    private readonly string? configuredHardLimit = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_HARD_LIMIT_BYTES");
    private readonly string? configuredRetention = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_RETENTION_DAYS");
    private readonly string? configuredCleanup = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_CLEANUP_SECONDS");
    private string? configuredCollection = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_ENABLED");
    private Process? process;
    private Process? collector;
    private int receiverPort = 4318;
    private int metricsPort;
    private long queueRejected;
    private long lastQueueRejected;
    private long exportLoss;
    private long writerRejected;
    private long lastWriterRejected;
    private long storageBytes;
    private bool storageDegraded;
    private int operations;
    private string? writerFailure;
    private string? collectorFailure;
    private string? configurationFailure;
    private string? cleanupConfigurationFailure;
    private bool administrativelyStopped;
    private bool collectorStopped;
    private bool writerStopped;
    private bool writerStarted;
    private bool unavailable;
    private long retryAfter;
    private long collectorRetryAfter;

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
            var status = administrativelyStopped || writerStopped ? "Telemetry storage is stopped."
                : process is { HasExited: false } ? $"Telemetry storage is running at '{Endpoint}' ({(CollectionEnabled ? "collection" : "inspection")})."
                : unavailable || CollectionEnabled ? "Telemetry storage is unavailable." : "Telemetry storage is idle.";
            await ReadCollectorMetrics(cancellationToken);
            await ReadWriterHealth(cancellationToken);
            var collectorStatus = collectorStopped ? "Collector is stopped." : collector is { HasExited: false }
                ? $"Collector is running at 'https://127.0.0.1:{receiverPort}'."
                : CollectionEnabled ? "Collector is unavailable." : "Collector is disabled.";
            var counts = $"Collector queue rejected: {queueRejected} spans.\nCollector export loss: {Interlocked.Read(ref exportLoss)} spans.\nWriter rejected: {writerRejected} spans.\nStorage allocated: {storageBytes} bytes.\nTelemetry storage degraded: {storageDegraded}.";
            var failures = new[]
            {
                configurationFailure is null ? null : $"Telemetry configuration failure: {configurationFailure}",
                cleanupConfigurationFailure is null ? null : $"Telemetry configuration failure: {cleanupConfigurationFailure}",
                writerFailure is null ? null : $"Telemetry storage most recent failure: {writerFailure}",
                collectorFailure is null ? null : $"Collector most recent failure: {collectorFailure}"
            };
            return string.Join("\n", new[] { status, collectorStatus, counts }.Concat(failures.OfType<string>()));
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
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException or UnauthorizedAccessException)
        {
            configuredCollection = null;
            configurationFailure = $"Invalid telemetry configuration: {exception.Message}";
        }

        var interval = TimeSpan.FromHours(1);
        if (configuredCleanup is not null && (!double.TryParse(configuredCleanup, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) || seconds < 1 || seconds > 86400))
            cleanupConfigurationFailure = "CYLON_TELEMETRY_CLEANUP_SECONDS must be between 1 and 86400.";
        else if (configuredCleanup is not null)
            interval = TimeSpan.FromSeconds(double.Parse(configuredCleanup, System.Globalization.CultureInfo.InvariantCulture));
        long nextCleanup = 0;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await gate.WaitAsync(stopping);
                try
                {
                    if (!administrativelyStopped && CollectionEnabled)
                    {
                        await EnsureStorage(stopping);
                        if (writerStarted && !collectorStopped) await EnsureCollector(stopping);
                        await ReadCollectorMetrics(stopping);
                        await ReadWriterHealth(stopping);
                    }
                }
                finally { gate.Release(); }
                if (Environment.TickCount64 >= nextCleanup)
                {
                    var success = await Cleanup(stopping);
                    nextCleanup = Environment.TickCount64 + (long)(success ? interval : RetryDelay).TotalMilliseconds;
                }
                await Task.Delay(RetryDelay, stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    private async Task<bool> Cleanup(CancellationToken stopping)
    {
        var leased = false;
        await gate.WaitAsync(stopping);
        try
        {
            if (administrativelyStopped || !await EnsureStorage(stopping)) return false;
            operations++;
            leased = true;
        }
        finally { gate.Release(); }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await client.PostAsync(new Uri(Endpoint, "/retention/cleanup"), null, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Cleanup returned HTTP {(int)response.StatusCode}.");
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            if (stopping.IsCancellationRequested) throw;
            RecordFailure($"Telemetry cleanup failed: {exception.Message}");
            return false;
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

    internal void LoadConfiguration()
    {
        var value = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_ENABLED");
        var newReceiverPort = 4318;
        var path = Path.Combine(dataDirectory, "telemetry", "config.json");
        if (File.Exists(path))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path));
            if (config.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Telemetry configuration must be a JSON object.");
            if (config.RootElement.TryGetProperty("receiverPort", out var port) &&
                (port.ValueKind != JsonValueKind.Number || !port.TryGetInt32(out newReceiverPort) || newReceiverPort is < 1 or > 65535))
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
        _ = Endpoint;
        configuredCollection = value;
        receiverPort = newReceiverPort;
        configurationFailure = null;
    }

    private static void CheckCertificateAccess()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("CYLON_TEST_CERTIFICATE_ACCESS_DENIED_FILE") is { } gateFile && File.Exists(gateFile))
            throw new UnauthorizedAccessException("Test certificate access denied.");
#endif
    }

    private async Task EnsureCollector(CancellationToken stopping)
    {
        if (collector is { HasExited: false })
        {
            var currentCertificate = Path.Combine(dataDirectory, "telemetry", "collector.crt");
            try
            {
                CheckCertificateAccess();
                using var current = X509CertificateLoader.LoadCertificateFromFile(currentCertificate);
                if (current.NotAfter >= DateTime.UtcNow.AddDays(30)) return;
                await StopCollector();
            }
            catch (UnauthorizedAccessException exception)
            {
                await StopCollector();
                RecordCollectorFailure($"Collector could not start at 'https://127.0.0.1:{receiverPort}': {exception.Message}");
                return;
            }
            catch (Exception exception) when (exception is IOException or CryptographicException)
            {
                await StopCollector();
            }
        }
        else if (collector is not null)
        {
            RecordCollectorFailure($"The Collector exited unexpectedly with code {collector.ExitCode}.");
            collector.Dispose();
            collector = null;
            return;
        }
        collector?.Dispose();
        collector = null;
        if (Environment.TickCount64 < collectorRetryAfter) return;
        try
        {
            var (platform, fileName) = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 when OperatingSystem.IsWindows() => ("windows-amd64", "otelcol.exe"),
                Architecture.X64 when OperatingSystem.IsLinux() => ("linux-amd64", "otelcol"),
                Architecture.Arm64 when OperatingSystem.IsLinux() => ("linux-arm64", "otelcol"),
                _ => throw new InvalidOperationException("The bundled Collector supports Linux x64, Linux ARM64, and Windows x64.")
            };
            var executable = Path.Combine(AppContext.BaseDirectory, "collector", platform, fileName);
            if (!File.Exists(executable)) throw new InvalidOperationException("The bundled Collector is missing.");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
            var directory = Path.Combine(dataDirectory, "telemetry");
            Directory.CreateDirectory(directory);
            var certificate = Path.Combine(directory, "collector.crt");
            var key = Path.Combine(directory, "collector.key");
            CheckCertificateAccess();
            var renew = true;
            try
            {
                using var existing = X509Certificate2.CreateFromPemFile(certificate, key);
                renew = existing.NotBefore > DateTime.UtcNow || existing.NotAfter < DateTime.UtcNow.AddDays(30);
            }
            catch (Exception exception) when (exception is IOException or CryptographicException or ArgumentException) { }
            if (renew)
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
                var newKey = key + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var newCertificate = certificate + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using (var output = new StreamWriter(new FileStream(newKey, options)))
                        output.Write(rsa.ExportPkcs8PrivateKeyPem());
                    File.WriteAllText(newCertificate, generated.ExportCertificatePem());
                    File.Move(newKey, key, true);
                    File.Move(newCertificate, certificate, true);
                }
                finally
                {
                    File.Delete(newKey);
                    File.Delete(newCertificate);
                }
            }
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                metricsPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            lastQueueRejected = 0;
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
      level: normal
      readers:
        - pull:
            exporter:
              prometheus:
                host: 127.0.0.1
                port: {metricsPort}
  pipelines:
    traces:
      receivers: [otlp]
      processors: [memory_limiter]
      exporters: [otlp_http]
""";
            File.WriteAllText(config, yaml);
            var program = OperatingSystem.IsWindows() ? Environment.ProcessPath! : executable;
            var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (OperatingSystem.IsWindows())
            {
                if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
                start.ArgumentList.Add("--collector-run");
                start.ArgumentList.Add(executable);
                start.ArgumentList.Add(config);
            }
            else
            {
                start.ArgumentList.Add("--config");
                start.ArgumentList.Add(config);
            }
            collector = Process.Start(start) ?? throw new InvalidOperationException("Could not start Collector.");
            collector.OutputDataReceived += (_, args) => RecordCollectorOutput(args.Data);
            collector.ErrorDataReceived += (_, args) => RecordCollectorOutput(args.Data);
            collector.BeginOutputReadLine();
            collector.BeginErrorReadLine();
            await Task.Delay(500, stopping);
            if (collector.HasExited) throw new InvalidOperationException($"Collector exited with code {collector.ExitCode}.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or Win32Exception)
        {
            RecordCollectorFailure($"Collector could not start at 'https://127.0.0.1:{receiverPort}': {exception.Message}");
            collector?.Dispose();
            collector = null;
        }
    }

    internal void RecordCollectorOutput(string? line)
    {
        if (line is null || !(line.Contains("Exporting failed. Dropping data.", StringComparison.Ordinal)
            || line.Contains("Failed to split request.", StringComparison.Ordinal))) return;
        var start = line.IndexOf('{');
        if (start < 0) return;
        try
        {
            using var payload = JsonDocument.Parse(line[start..]);
            if (payload.RootElement.ValueKind != JsonValueKind.Object) return;
            if (!payload.RootElement.TryGetProperty("otelcol.signal", out var signal) || signal.ValueKind != JsonValueKind.String || signal.GetString() != "traces") return;
            if (payload.RootElement.TryGetProperty("dropped_items", out var dropped) && dropped.ValueKind == JsonValueKind.Number && dropped.TryGetInt64(out var count) && count > 0)
                Interlocked.Add(ref exportLoss, count);
            else if (payload.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            {
                var text = error.GetString();
                var marker = "dropping items: ";
                var index = text?.LastIndexOf(marker, StringComparison.Ordinal) ?? -1;
                if (index >= 0 && long.TryParse(text![(index + marker.Length)..], out var splitCount) && splitCount > 0)
                    Interlocked.Add(ref exportLoss, splitCount);
            }
        }
        catch (JsonException) { }
    }

    private void RecordStorageOutput(string? line)
    {
        if (line is null || !(line.Contains("fail", StringComparison.OrdinalIgnoreCase)
            || line.Contains("error", StringComparison.OrdinalIgnoreCase))) return;
        RecordFailure($"Telemetry storage: {line}");
    }

    private async Task ReadCollectorMetrics(CancellationToken cancellationToken)
    {
        if (collector is not { HasExited: false } || metricsPort == 0) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
            var metrics = await client.GetStringAsync($"http://127.0.0.1:{metricsPort}/metrics", timeout.Token);
            long total = 0;
            foreach (var line in metrics.Split('\n'))
            {
                if (!line.StartsWith("otelcol_exporter_enqueue_failed_spans", StringComparison.Ordinal)) continue;
                var index = line.LastIndexOf(' ');
                if (index >= 0 && long.TryParse(line[(index + 1)..], out var value)) total += value;
            }
            if (total >= lastQueueRejected)
            {
                queueRejected += total - lastQueueRejected;
                lastQueueRejected = total;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException) { }
    }

    private async Task ReadWriterHealth(CancellationToken cancellationToken)
    {
        if (process is not { HasExited: false }) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
            using var response = await client.GetAsync(new Uri(Endpoint, "/health"), timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
            ApplyWriterHealth(json.RootElement);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException) { }
    }

    internal void ApplyWriterHealth(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        if (root.TryGetProperty("storageBytes", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var bytes)) storageBytes = bytes;
        if (root.TryGetProperty("degraded", out var degraded)) storageDegraded = degraded.ValueKind == JsonValueKind.True;
        if (root.TryGetProperty("rejectedSpans", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var total) && total >= lastWriterRejected)
        {
            writerRejected += total - lastWriterRejected;
            lastWriterRejected = total;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    private delegate bool ConsoleControlHandler(uint controlEvent);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleControlHandler handler, bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint processCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int handle, IntPtr value);

    private static string ConsoleProcesses()
    {
        var processes = new uint[256];
        var count = GetConsoleProcessList(processes, (uint)processes.Length);
        var error = count == 0 ? Marshal.GetLastWin32Error() : 0;
        return $"consoleHandle={GetConsoleWindow()}, count={count}, error={error}, pids={string.Join(",", processes.Take((int)Math.Min(count, (uint)processes.Length)))}";
    }

    internal static async Task<int> RunWindowsCollector(string executable, string config)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        var dataDirectory = Directory.GetParent(Path.GetDirectoryName(config)!)!.FullName;
        void Log(string message) => HostDiagnosticLog.Write(dataDirectory, $"Collector wrapper {Environment.ProcessId}: {message}", "collector-debug.log");
        Log($"Starting; {ConsoleProcesses()}.");
        var handles = new[] { -10, -11, -12 }.Select(id => (Id: id, Value: GetStdHandle(id))).ToArray();
        if (!FreeConsole() || !AllocConsole())
        {
            Log($"Could not isolate Collector console: error={Marshal.GetLastWin32Error()}.");
            return 1;
        }
        foreach (var handle in handles)
            if (!SetStdHandle(handle.Id, handle.Value))
            {
                Log($"Could not restore standard handle {handle.Id}: error={Marshal.GetLastWin32Error()}.");
                return 1;
            }
        Log($"Isolated console; {ConsoleProcesses()}.");
        ShowWindow(GetConsoleWindow(), 0);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = false };
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(config);
        using var child = Process.Start(start);
        if (child is null) return 1;
        Log($"Started Collector process {child.Id}; {ConsoleProcesses()}.");
        var exited = child.WaitForExitAsync();
        if (await Task.WhenAny(exited, Console.In.ReadLineAsync()) != exited)
        {
            Log($"Received stop input; {ConsoleProcesses()}.");
            ConsoleControlHandler ignore = _ => true;
            var handlerInstalled = SetConsoleCtrlHandler(ignore, true);
            var handlerError = handlerInstalled ? 0 : Marshal.GetLastWin32Error();
            Log($"Control handler installed={handlerInstalled}, error={handlerError}; {ConsoleProcesses()}.");
            var signalSent = handlerInstalled && GenerateConsoleCtrlEvent(1, 0);
            var signalError = signalSent || !handlerInstalled ? 0 : Marshal.GetLastWin32Error();
            Log($"Control break sent={signalSent}, error={signalError}.");
            if (!handlerInstalled || !signalSent)
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await exited;
                return 1;
            }
            await exited;
            GC.KeepAlive(ignore);
        }
        Log($"Collector exited with code {child.ExitCode}.");
        return child.ExitCode;
    }

    private async Task<string?> StopCollector()
    {
        if (collector is null) return null;
        try
        {
            await ReadCollectorMetrics(CancellationToken.None);
            if (!collector.HasExited)
            {
                if (OperatingSystem.IsLinux()) kill(collector.Id, 15);
                else if (OperatingSystem.IsWindows())
                {
                    HostDiagnosticLog.Write(dataDirectory, $"Host {Environment.ProcessId} sending stop to Collector wrapper {collector.Id}; {ConsoleProcesses()}.");
                    try { await collector.StandardInput.WriteLineAsync("stop"); }
                    catch (IOException) { RecordCollectorFailure("Could not request a graceful Collector shutdown."); }
                    HostDiagnosticLog.Write(dataDirectory, "Collector stop input sent.");
                }
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await collector.WaitForExitAsync(timeout.Token);
                collector.WaitForExit();
                if (OperatingSystem.IsWindows() && collector.ExitCode != 0)
                {
                    const string message = "The Collector did not stop cleanly.";
                    RecordCollectorFailure(message);
                    return message;
                }
                return null;
            }
            catch (OperationCanceledException)
            {
                if (!collector.HasExited) collector.Kill(entireProcessTree: true);
                const string message = "Collector did not drain within five seconds.";
                RecordCollectorFailure(message);
                return message;
            }
        }
        finally { collector.Dispose(); collector = null; }
    }

    private async Task<bool> EnsureStorage(CancellationToken stopping)
    {
        if (writerStopped) return false;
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
            var start = CompanionProcess.Create(assembly);
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.Environment["ASPNETCORE_URLS"] = endpoint.AbsoluteUri;
            start.Environment["urls"] = endpoint.AbsoluteUri;
            start.Environment["Telemetry__DatabasePath"] = Path.Combine(dataDirectory, "telemetry", "traces.sqlite");
            if (configuredRetention is not null) start.Environment["Telemetry__RetentionDays"] = configuredRetention;
            if (configuredSoftLimit is not null) start.Environment["Telemetry__SoftLimitBytes"] = configuredSoftLimit;
            if (configuredHardLimit is not null) start.Environment["Telemetry__HardLimitBytes"] = configuredHardLimit;
            start.Environment["Telemetry__InspectionOnly"] = CollectionEnabled ? "false" : "true";
            start.Environment["Telemetry__HostReadyProof"] = readyProof;
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start telemetry storage.");
            process.OutputDataReceived += (_, args) => RecordStorageOutput(args.Data);
            process.ErrorDataReceived += (_, args) => RecordStorageOutput(args.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            lastWriterRejected = 0;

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
                        writerStarted = true;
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

    private void RecordCollectorFailure(string message)
    {
        collectorFailure = message;
        collectorRetryAfter = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
    }

    private void RecordFailure(string message)
    {
        writerFailure = message;
        unavailable = true;
        retryAfter = Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds;
    }

    public async Task<string> ControlWriter(bool restart, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            writerStopped = true;
            if (await StopStorage() is { } error) throw new ApiStartException(error);
            if (!restart) return "Telemetry writer stopped.";
            if (administrativelyStopped) throw new ApiStartException("Telemetry storage is stopped.");
            writerStopped = false;
            retryAfter = 0;
            if (!CollectionEnabled) return "Telemetry writer is ready to start on demand.";
            if (!await EnsureStorage(cancellationToken))
                throw new ApiStartException(writerFailure ?? "Telemetry writer is unavailable.");
            return "Telemetry writer is ready.";
        }
        finally { gate.Release(); }
    }

    public async Task<string> ControlCollector(bool restart, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            collectorStopped = true;
            if (await StopCollector() is { } error) throw new ApiStartException(error);
            if (!restart) return "Collector stopped.";
            if (administrativelyStopped || !CollectionEnabled)
                throw new ApiStartException("Telemetry collection is disabled or stopped.");
            if (!writerStarted && !await EnsureStorage(cancellationToken))
                throw new ApiStartException(writerFailure ?? "Telemetry storage is unavailable.");
            collectorStopped = false;
            collectorRetryAfter = 0;
            await EnsureCollector(cancellationToken);
            if (collector is not { HasExited: false })
                throw new ApiStartException(collectorFailure ?? "Collector is unavailable.");
            return "Collector is ready.";
        }
        finally { gate.Release(); }
    }

    public async Task<string> Control(bool restart, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            HostDiagnosticLog.Write(dataDirectory, $"Telemetry control started. Restart={restart}.");
            administrativelyStopped = true;
            HostDiagnosticLog.Write(dataDirectory, "Stopping Collector.");
            var collectorFailure = await StopCollector();
            HostDiagnosticLog.Write(dataDirectory, $"Collector stop completed: {collectorFailure ?? "ok"}.");
            HostDiagnosticLog.Write(dataDirectory, "Stopping telemetry storage.");
            var storageFailure = await StopStorage();
            HostDiagnosticLog.Write(dataDirectory, $"Telemetry storage stop completed: {storageFailure ?? "ok"}.");
            var failures = string.Join(" ", new[] { collectorFailure, storageFailure }.Where(value => value is not null));
            if (failures.Length > 0) throw new ApiStartException(failures);
            if (!restart) return "Telemetry storage stopped.";

            administrativelyStopped = false;
            collectorStopped = false;
            writerStopped = false;
            retryAfter = 0;
            collectorRetryAfter = 0;
            try { LoadConfiguration(); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or JsonException or UnauthorizedAccessException)
            {
                HostDiagnosticLog.Write(dataDirectory, $"Telemetry configuration reload failed: {exception}");
                configuredCollection = null;
                configurationFailure = $"Invalid telemetry configuration: {exception.Message}";
                throw new ApiStartException(configurationFailure);
            }
            HostDiagnosticLog.Write(dataDirectory, $"Telemetry configuration loaded. CollectionEnabled={CollectionEnabled}.");
            if (!CollectionEnabled) return "Telemetry storage is ready to start on demand.";
            HostDiagnosticLog.Write(dataDirectory, "Starting telemetry storage.");
            if (!await EnsureStorage(cancellationToken))
                throw new ApiStartException(writerFailure ?? "Telemetry storage is unavailable.");
            HostDiagnosticLog.Write(dataDirectory, "Telemetry storage started.");
            HostDiagnosticLog.Write(dataDirectory, "Starting Collector.");
            await EnsureCollector(cancellationToken);
            if (collector is not { HasExited: false })
                throw new ApiStartException(collectorFailure ?? "Collector is unavailable.");
            HostDiagnosticLog.Write(dataDirectory, "Collector started. Telemetry restart completed.");
            return $"Telemetry storage is ready at '{Endpoint}'.";
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Stop(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var collectorFailure = await StopCollector();
            var storageFailure = await StopStorage();
            return string.Join(" ", new[] { collectorFailure, storageFailure }.Where(value => value is not null)) is { Length: > 0 } failures
                ? failures : null;
        }
        finally { gate.Release(); }
    }

    private async Task<string?> StopStorage()
    {
        if (process is null) return null;
        try
        {
            await ReadWriterHealth(CancellationToken.None);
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
