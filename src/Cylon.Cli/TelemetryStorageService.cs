using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cylon.Cli;

internal sealed class TelemetryStorageService(string dataDirectory) : IDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly string? configuredPort = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_STORAGE_PORT");
    private readonly string? configuredRetention = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_RETENTION_DAYS");
    private readonly string? configuredCleanup = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_CLEANUP_SECONDS");
    private readonly string? configuredCollection = Environment.GetEnvironmentVariable("CYLON_TELEMETRY_ENABLED");
    private Process? process;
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
            return failure is null ? status : $"{status}\nTelemetry storage most recent failure: {failure}";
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
            if (configuredCollection is not null && !bool.TryParse(configuredCollection, out _))
                RecordFailure("CYLON_TELEMETRY_ENABLED must be true or false.");
            _ = Endpoint;
        }
        catch (InvalidOperationException exception) { RecordFailure(exception.Message); }

        var interval = TimeSpan.FromHours(1);
        if (configuredCleanup is not null && (!double.TryParse(configuredCleanup, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) || seconds < 1 || seconds > 86400))
            RecordFailure("CYLON_TELEMETRY_CLEANUP_SECONDS must be between 1 and 86400.");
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
                    if (CollectionEnabled && !administrativelyStopped) await EnsureStorage(stopping);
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
            if (configuredRetention is not null) start.Environment["Telemetry__RetentionDays"] = configuredRetention;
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
            if (await StopStorage() is { } error) throw new ApiStartException(error);
            if (!restart) return "Telemetry storage stopped.";

            administrativelyStopped = false;
            retryAfter = 0;
            if (!CollectionEnabled) return "Telemetry storage is ready to start on demand.";
            if (!await EnsureStorage(cancellationToken))
                throw new ApiStartException(failure ?? "Telemetry storage is unavailable.");
            return $"Telemetry storage is ready at '{Endpoint}'.";
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Stop(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try { return await StopStorage(); }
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
        process?.Dispose();
        client.Dispose();
    }
}
