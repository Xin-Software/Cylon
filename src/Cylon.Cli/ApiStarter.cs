using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Cylon.Infrastructure.Persistence;

namespace Cylon.Cli;

internal static class ApiStarter
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static string? TestHostApiRuntime { private get; set; }

    public static string Start(string workingDirectory, CancellationToken cancellationToken = default,
        Action<TrackedApi>? capture = null, Func<ApiState?>? expected = null, string? hostControlDirectory = null) =>
        StartDatabase(RepositoryInitializer.ResolveDatabasePath(workingDirectory),
            () => RepositoryInitializer.Initialize(workingDirectory), null, null, cancellationToken, capture, expected, hostControlDirectory);

    internal static string StartHostApi(string databasePath, string stateDirectory, int port, CancellationToken cancellationToken,
        Action<TrackedApi> capture, Func<ApiState?> expected, string hostControlDirectory) =>
        StartDatabase(databasePath, () => InitializeHostDatabase(databasePath),
            stateDirectory, port, cancellationToken, capture, expected, hostControlDirectory);

    private static void InitializeHostDatabase(string databasePath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            SqliteDatabaseInitializer.InitializeShared(databasePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            throw new ApiStartException($"Could not initialize the host API database: {exception.Message}");
        }
    }

    private static string StartDatabase(string databasePath, Action initialize, string? stateDirectory, int? port,
        CancellationToken cancellationToken, Action<TrackedApi>? capture, Func<ApiState?>? expected,
        string? hostControlDirectory = null)
    {
        stateDirectory ??= Path.GetDirectoryName(databasePath)!;
        try
        {
            Directory.CreateDirectory(stateDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ApiStartException($"Could not create API state directory: {exception.Message}");
        }

        using var startLock = AcquireLock(Path.Combine(stateDirectory, "api-start.lock"), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        initialize();
        var statePath = Path.Combine(stateDirectory, "api-state.json");
        var captureAllowed = false;
        try
        {
            var existingState = ReadStateIfPresent(statePath);
            var expectedState = expected?.Invoke();
            if (expectedState is not null)
            {
                if (existingState is not null && !SameProcessIdentity(existingState, expectedState))
                    throw new ApiStartException("The tracked API state changed before recovery.");
                if (existingState is null && IsSameLiveProcess(expectedState))
                    throw new ApiStartException("The tracked API state is unavailable while its process is running.");
            }
            captureAllowed = true;
            if (existingState is not null)
            {
                if (existingState.Address is not null && IsHealthy(existingState, cancellationToken))
                    return existingState.Address;

                if (existingState.Address is null)
                {
                    var recoveredAddress = RecoverPendingStart(existingState, stateDirectory, statePath, cancellationToken);
                    if (recoveredAddress is not null)
                        return recoveredAddress;
                }

                var processStatus = GetProcessStatus(existingState);
                if (processStatus is not ProcessStatus.Exited)
                {
                    var detail = processStatus is ProcessStatus.Running
                        ? "The Cylon API process is still running but failed token-verified health."
                        : "The Cylon API state exists, but this process cannot confirm that its API has stopped.";
                    throw new ApiStartException($"{detail} Preserving state and refusing to start another API.");
                }

                DeleteState(statePath);
            }

            return LaunchApi(databasePath, stateDirectory, statePath, port, cancellationToken, capture, hostControlDirectory);
        }
        finally
        {
            if (captureAllowed && capture is not null)
            {
                try
                {
                    var state = ReadStateIfPresent(statePath);
                    if (state is not null) capture(new TrackedApi(stateDirectory, port.HasValue ? null : databasePath, state));
                }
                catch (ApiStartException) { }
            }
        }
    }

    public static string? Status(string workingDirectory, CancellationToken cancellationToken = default,
        Func<ApiState?>? expected = null) =>
        StatusDatabase(RepositoryInitializer.ResolveDatabasePath(workingDirectory), cancellationToken, expected);

    internal static string? StatusDatabase(string databasePath, CancellationToken cancellationToken,
        Func<ApiState?>? expected, string? hostStateDirectory = null)
    {
        var stateDirectory = hostStateDirectory ?? Path.GetDirectoryName(databasePath)!;
        if (!Directory.Exists(stateDirectory))
            throw NotInitialized();

        using var statusDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        statusDeadline.CancelAfter(TimeSpan.FromSeconds(1));
        FileStream startLock;
        try { startLock = AcquireLock(Path.Combine(stateDirectory, "api-start.lock"), statusDeadline.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiStartException("Cylon API is unavailable or starting.");
        }
        using var heldLock = startLock;
        if (hostStateDirectory is null && !File.Exists(databasePath))
            throw NotInitialized();

        var statePath = Path.Combine(stateDirectory, "api-state.json");
        var state = ReadStateIfPresent(statePath);
        var expectedState = expected?.Invoke();
        if (state is not null && expectedState is not null && !SameProcessIdentity(state, expectedState))
            throw new ApiStartException("The tracked API state changed before recovery.");
        if (state is null)
            return null;

        var address = state.Address;
        if (address is null && state.StartupAddressFile is not null)
        {
            var addressPath = Path.Combine(stateDirectory, state.StartupAddressFile);
            if (File.Exists(addressPath))
            {
                try
                {
                    address = File.ReadAllText(addressPath).Trim();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new ApiStartException($"Could not read the Cylon API recovery address: {exception.Message}");
                }

                if (!IsValidAddress(address))
                    throw new ApiStartException("The Cylon API recovery file contains an invalid loopback address.");
            }
        }

        if (address is null)
            throw new ApiStartException(
                "The Cylon API state has no published address. Its state was preserved because health cannot be checked.");

        var healthState = state with { Address = address };
        if (!IsHealthy(healthState, cancellationToken))
            throw new ApiStartException(
                "The Cylon API health check failed. Its state was preserved because the API may be unreachable.");

        return address;
    }

    internal sealed record TrackedApi(string StateDirectory, string? RepositoryDatabasePath, ApiState State);

    internal static TrackedApi? FindTrackedHostApi(string stateDirectory)
    {
        var statePath = Path.Combine(stateDirectory, "api-state.json");
        return ReadStateIfPresent(statePath) is { } state ? new TrackedApi(stateDirectory, null, state) : null;
    }

    internal static bool StopTracked(TrackedApi tracked, bool rejectReplacement = false) =>
        StopDatabase(tracked.StateDirectory, tracked.RepositoryDatabasePath, tracked.State, rejectReplacement);

    public static bool Stop(string workingDirectory)
    {
        var databasePath = RepositoryInitializer.ResolveDatabasePath(workingDirectory);
        return StopDatabase(Path.GetDirectoryName(databasePath)!, databasePath);
    }

    private static bool StopDatabase(string stateDirectory, string? repositoryDatabasePath,
        ApiState? tracked = null, bool rejectReplacement = false)
    {
        if (!Directory.Exists(stateDirectory))
        {
            if (tracked is not null) return ConfirmTrackedStopped(tracked);
            throw NotInitialized();
        }

        using var startLock = AcquireLock(Path.Combine(stateDirectory, "api-start.lock"));
        if (repositoryDatabasePath is not null && !File.Exists(repositoryDatabasePath))
        {
            if (tracked is not null) return ConfirmTrackedStopped(tracked);
            throw NotInitialized();
        }

        var statePath = Path.Combine(stateDirectory, "api-state.json");
        var state = ReadStateIfPresent(statePath);
        if (tracked is not null && (state is null || !SameProcessIdentity(state, tracked)))
        {
            if (rejectReplacement && state is not null)
                throw new ApiStartException("The tracked API was not stopped because its state changed.");
            return ConfirmTrackedStopped(tracked);
        }
        if (state is null)
            return false;

        if (!IsSameLiveProcess(state))
        {
            DeleteState(statePath);
            return false;
        }

        if (!IsHealthy(state))
        {
            if (!IsSameLiveProcess(state))
            {
                DeleteState(statePath);
                return false;
            }

            throw new ApiStartException(
                "A Cylon API process is still running but failed token-verified health.");
        }

        if (!IsSameLiveProcess(state))
        {
            DeleteState(statePath);
            return false;
        }

        using var client = CreateControlClient(state);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(new Uri(state.Address!), "/_cylon/shutdown"))
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        try
        {
            using var response = client.SendAsync(request)
                .WaitAsync(HealthTimeout).GetAwaiter().GetResult();
            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                if (!IsSameLiveProcess(state))
                {
                    DeleteState(statePath);
                    return false;
                }

                throw new ApiStartException(
                    $"The Cylon API rejected the graceful shutdown request with HTTP {(int)response.StatusCode}.");
            }
        }
        catch (ApiStartException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException or TimeoutException)
        {
            if (!IsSameLiveProcess(state))
            {
                DeleteState(statePath);
                return false;
            }

            throw new ApiStartException(
                $"Could not request graceful shutdown of the Cylon API: {exception.Message}");
        }

        var exited = WaitForExit(state, ShutdownTimeout);
        if (!IsSameLiveProcess(state))
        {
            DeleteState(statePath);
            return true;
        }

        if (exited)
            throw new ApiStartException(
                "The Cylon API process exit could not be confirmed. Its process state was retained.");

        throw new ApiStartException(
            "The Cylon API did not stop within five seconds. Its process state was retained.");
    }

    private static bool SameProcessIdentity(ApiState first, ApiState second) =>
        first.ProcessId == second.ProcessId
        && first.ProcessStartTime == second.ProcessStartTime
        && first.ProcessNamespace == second.ProcessNamespace
        && first.ControlToken == second.ControlToken;

    private static bool ConfirmTrackedStopped(ApiState tracked)
    {
        if (IsSameLiveProcess(tracked))
            throw new ApiStartException("The tracked API process is still running but its state is unavailable or changed. Token-verified health was not checked.");
        return false;
    }

    private static InitializationException NotInitialized() =>
        new("The Cylon repository is not initialized. Run 'cylon init' first.");

    private static FileStream AcquireLock(string lockPath, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception)
            {
                if (DateTime.UtcNow >= deadline)
                    throw new ApiStartException(
                        $"Timed out waiting for another Cylon API start command: {exception.Message}");

                cancellationToken.WaitHandle.WaitOne(50);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new ApiStartException($"Could not acquire the API start lock: {exception.Message}");
            }
        }
    }

    private static ApiState? ReadStateIfPresent(string statePath)
    {
        if (!File.Exists(statePath))
            return null;

        try
        {
            var state = JsonSerializer.Deserialize<ApiState>(File.ReadAllText(statePath), JsonOptions);
            if (state is null
                || state.ProcessId <= 0
                || string.IsNullOrEmpty(state.ProcessStartTime)
                || !IsValidProcessStartTime(state.ProcessStartTime)
                || string.IsNullOrEmpty(state.ControlToken)
                || state.ControlToken.Length != 64
                || !state.ControlToken.All(Uri.IsHexDigit)
                || (state.Address is not null && !IsValidAddress(state.Address))
                || (state.StartupAddressFile is not null && !IsValidStartupFileName(state.StartupAddressFile)))
                throw new JsonException("The state does not contain a valid process identity and control token.");

            return state;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ApiStartException(
                $"The Cylon API state file '{statePath}' is invalid. Refusing to start another API: {exception.Message}");
        }
    }

    private static bool IsSameLiveProcess(ApiState state)
    {
        try
        {
            using var process = Process.GetProcessById(state.ProcessId);
            if (process.HasExited)
                return false;

            return GetProcessStartTime(process) == state.ProcessStartTime;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (IOException exception)
        {
            try
            {
                if (ProcessHasExited(state.ProcessId))
                    return false;
            }
            catch (Exception verificationException) when (verificationException is InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                throw new ApiStartException(
                    $"Could not verify process {state.ProcessId} from the Cylon API state file: {verificationException.Message}");
            }

            throw new ApiStartException(
                $"Could not verify process {state.ProcessId} from the Cylon API state file: {exception.Message}");
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new ApiStartException(
                $"Could not verify process {state.ProcessId} from the Cylon API state file: {exception.Message}");
        }
    }

    private static ProcessStatus GetProcessStatus(ApiState state)
    {
        var currentNamespace = GetProcessNamespace();
        if (currentNamespace is null
            || (state.ProcessNamespace is null && !OperatingSystem.IsWindows())
            || (state.ProcessNamespace is not null
                && !string.Equals(currentNamespace, state.ProcessNamespace, StringComparison.Ordinal)))
            return ProcessStatus.Unverifiable;

        try
        {
            using var process = Process.GetProcessById(state.ProcessId);
            if (process.HasExited)
                return ProcessStatus.Exited;

            var processStartTime = GetProcessStartTime(process);
            if (processStartTime is null)
                return ProcessStatus.Unverifiable;

            return string.Equals(processStartTime, state.ProcessStartTime, StringComparison.Ordinal)
                ? ProcessStatus.Running
                : ProcessStatus.Exited;
        }
        catch (ArgumentException)
        {
            return ProcessStatus.Exited;
        }
        catch (Exception exception) when (exception is IOException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return ProcessStatus.Unverifiable;
        }
    }

    private static string? GetProcessNamespace()
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                return new FileInfo("/proc/self/ns/pid").LinkTarget;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return OperatingSystem.IsWindows() ? "windows" : null;
    }

    private static string LaunchApi(string databasePath, string stateDirectory, string statePath,
        int? port, CancellationToken cancellationToken, Action<TrackedApi>? capture, string? hostControlDirectory)
    {
        var apiAssembly = Path.Combine(AppContext.BaseDirectory, "api", "Cylon.Api.dll");
        if (!File.Exists(apiAssembly))
            throw new ApiStartException(
                $"The bundled Cylon API was not found at '{apiAssembly}'. Build or install the CLI with its API companion.");

        var addressFile = Path.Combine(stateDirectory, $"api-startup-{Guid.NewGuid():N}.address");
        var controlToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var runtime = (port.HasValue ? TestHostApiRuntime : null)
            ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var startInfo = new ProcessStartInfo(runtime)
        {
            WorkingDirectory = Path.GetDirectoryName(apiAssembly)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(apiAssembly);
        startInfo.Environment["Cylon__Api__HostMode"] = port.HasValue ? "true" : "false";
        if (!port.HasValue)
            startInfo.Environment["Cylon__Api__WorkspaceRoot"] = Directory.GetParent(stateDirectory)!.FullName;
        if (hostControlDirectory is not null)
            startInfo.Environment["Cylon__Telemetry__HostControlDirectory"] = hostControlDirectory;
        startInfo.Environment["Cylon__Api__DatabasePath"] = databasePath;
        startInfo.Environment["Cylon__Api__ControlToken"] = controlToken;
        startInfo.Environment["Cylon__Api__AddressFile"] = addressFile;
        startInfo.Environment["urls"] = $"http://127.0.0.1:{port ?? 0}";

        cancellationToken.ThrowIfCancellationRequested();
        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new ApiStartException("The Cylon API process did not start.");
        }
        catch (ApiStartException)
        {
            throw;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
            or IOException or InvalidOperationException)
        {
            throw new ApiStartException($"The Cylon API process could not start: {exception.Message}");
        }

        using (process)
        {
            process.StandardInput.Close();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            ApiState state;
            try
            {
                state = new ApiState(
                    process.Id,
                    GetProcessStartTime(process)
                        ?? throw new InvalidOperationException("The Cylon API process exited before its identity was recorded."),
                    null,
                    controlToken,
                    Path.GetFileName(addressFile),
                    GetProcessNamespace());
                capture?.Invoke(new TrackedApi(stateDirectory, port.HasValue ? null : databasePath, state));
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or System.ComponentModel.Win32Exception or IOException)
            {
                throw new ApiStartException(
                    $"Could not record the Cylon API process identity: {exception.Message}");
            }

            try
            {
                WriteState(statePath, state);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var cleanupWarning = CleanupAfterPendingStateFailure(process, state, addressFile, statePath);
                throw new ApiStartException(
                    $"Could not record the Cylon API process identity: {exception.Message}{cleanupWarning}");
            }

            string address;
            try
            {
                address = WaitForAddress(process, addressFile, outputTask, errorTask, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CleanupCancelledLaunch(process, statePath, addressFile);
                throw;
            }
            catch (ApiStartException)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ApiStartException($"Could not read the Cylon API startup status: {exception.Message}");
            }

            state = state with { Address = address, StartupAddressFile = null };
            try
            {
                WriteState(statePath, state);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ApiStartException($"Could not publish the Cylon API address: {exception.Message}");
            }

            bool healthy;
            try { healthy = IsHealthy(state, cancellationToken); }
            catch (OperationCanceledException)
            {
                CleanupCancelledLaunch(process, statePath, addressFile);
                throw;
            }
            if (!healthy)
            {
                TryDeleteFile(addressFile);
                ClearStateIfProcessExited(process, statePath);
                throw new ApiStartException(
                    "The Cylon API started but failed token-verified health. Its process state was retained when it may still be running.");
            }

            TryDeleteFile(addressFile);
            return address;
        }
    }

    private static void CleanupCancelledLaunch(Process process, string statePath, string addressFile)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
            ClearStateIfProcessExited(process, statePath);
            TryDeleteFile(addressFile);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static string? RecoverPendingStart(ApiState state, string stateDirectory, string statePath, CancellationToken cancellationToken)
    {
        if (state.StartupAddressFile is null)
            throw new ApiStartException(
                "A Cylon API process is still starting without a recovery file. Refusing to start another API.");

        var addressFile = Path.Combine(stateDirectory, state.StartupAddressFile);
        var deadline = DateTime.UtcNow + StartupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(addressFile))
            {
                string address;
                try
                {
                    address = File.ReadAllText(addressFile).Trim();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new ApiStartException($"Could not read the Cylon API recovery address: {exception.Message}");
                }

                if (!IsValidAddress(address))
                    throw new ApiStartException("The Cylon API recovery file contains an invalid loopback address.");

                var recoveredState = state with { Address = address, StartupAddressFile = null };
                if (IsHealthy(recoveredState, cancellationToken))
                {
                    try
                    {
                        WriteState(statePath, recoveredState);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        throw new ApiStartException($"Could not publish the recovered Cylon API address: {exception.Message}");
                    }

                    TryDeleteFile(addressFile);
                    return address;
                }
            }

            if (GetProcessStatus(state) is ProcessStatus.Exited)
            {
                DeleteState(statePath);
                return null;
            }

            cancellationToken.WaitHandle.WaitOne(50);
        }

        throw new ApiStartException(
            "The Cylon API startup state could not be verified. Its state was preserved; refusing to start another API.");
    }

    private static string WaitForAddress(Process process, string addressFile, Task<string> outputTask, Task<string> errorTask, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + StartupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var errorPath = $"{addressFile}.error";
            if (File.Exists(errorPath))
            {
                var startupError = File.ReadAllText(errorPath).Trim();
                if (WaitForExit(process, TimeSpan.FromSeconds(2)))
                {
                    DeleteStateForProcess(process, Path.Combine(Path.GetDirectoryName(addressFile)!, "api-state.json"));
                    TryDeleteFile(addressFile);
                    TryDeleteFile(errorPath);
                }

                throw new ApiStartException(
                    string.IsNullOrEmpty(startupError)
                        ? "The Cylon API exited during startup."
                        : $"The Cylon API failed during startup: {startupError}");
            }

            if (File.Exists(addressFile))
            {
                var address = File.ReadAllText(addressFile).Trim();
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttp
                    && uri.Host == "127.0.0.1"
                    && uri.Port is > 0 and <= 65535)
                {
                    return uri.GetLeftPart(UriPartial.Authority);
                }

                throw new ApiStartException("The Cylon API published an invalid loopback address.");
            }

            if (HasExited(process))
            {
                DeleteStateForProcess(process, Path.Combine(Path.GetDirectoryName(addressFile)!, "api-state.json"));
                var output = GetCompletedOutput(outputTask);
                var error = GetCompletedOutput(errorTask);
                TryDeleteFile(addressFile);
                TryDeleteFile(errorPath);
                var detail = string.Join(Environment.NewLine, new[] { error, output }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                throw new ApiStartException(
                    string.IsNullOrWhiteSpace(detail)
                        ? "The Cylon API exited before publishing its bound address."
                        : $"The Cylon API exited during startup: {detail.Trim()}");
            }

            cancellationToken.WaitHandle.WaitOne(50);
        }

        throw new ApiStartException(
            "The Cylon API did not publish its bound address before the startup timeout. Its process state was retained.");
    }

    private static bool IsHealthy(ApiState state, CancellationToken cancellationToken = default)
    {
        if (state.Address is null)
            return false;

        using var client = CreateControlClient(state);
        try
        {
            using var response = client.GetAsync(new Uri(new Uri(state.Address), "/_cylon/health"), cancellationToken)
                .WaitAsync(HealthTimeout, cancellationToken).GetAwaiter().GetResult();
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            return false;
        }
    }

    private static HttpClient CreateControlClient(ApiState state)
    {
        var client = new HttpClient { Timeout = HealthTimeout };
        client.DefaultRequestHeaders.Add("X-Cylon-Control-Token", state.ControlToken);
        return client;
    }

    private static void WriteState(string statePath, ApiState state)
    {
        var temporaryPath = $"{statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                JsonSerializer.Serialize(stream, state, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, statePath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    private static bool WaitForExit(Process process, TimeSpan timeout)
    {
        try
        {
            return process.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static bool WaitForExit(ApiState state, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(state.ProcessId);
            if (process.HasExited || GetProcessStartTime(process) != state.ProcessStartTime)
                return true;

            return WaitForExit(process, timeout);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            throw new ApiStartException(
                $"Could not verify process {state.ProcessId} during API shutdown: {exception.Message}");
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static void ClearStateIfProcessExited(Process process, string statePath)
    {
        if (HasExited(process))
            DeleteStateForProcess(process, statePath);
    }

    private static string CleanupAfterPendingStateFailure(
        Process process,
        ApiState state,
        string addressFile,
        string statePath)
    {
        var recoveryState = state;
        var shutdownRequested = false;
        try
        {
            var deadline = DateTime.UtcNow + StartupTimeout;
            while (DateTime.UtcNow < deadline)
            {
                if (!IsSameLiveProcess(state))
                    break;

                if (File.Exists(addressFile))
                {
                    var address = File.ReadAllText(addressFile).Trim();
                    if (IsValidAddress(address))
                    {
                        recoveryState = state with { Address = address };
                        if (IsSameLiveProcess(recoveryState) && IsHealthy(recoveryState))
                        {
                            using var client = CreateControlClient(recoveryState);
                            using var request = new HttpRequestMessage(
                                HttpMethod.Post,
                                new Uri(new Uri(address), "/_cylon/shutdown"))
                            {
                                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
                            };
                            using var response = client.SendAsync(request)
                                .WaitAsync(HealthTimeout).GetAwaiter().GetResult();
                            if (response.StatusCode == HttpStatusCode.Accepted)
                                shutdownRequested = true;

                            break;
                        }
                    }
                }

                Thread.Sleep(50);
            }
        }
        catch (Exception exception) when (exception is ApiStartException or IOException
            or UnauthorizedAccessException or HttpRequestException or TaskCanceledException
            or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        try
        {
            if (!IsSameLiveProcess(recoveryState))
            {
                TryDeleteFile(addressFile);
                TryDeleteFile($"{addressFile}.error");
                return string.Empty;
            }

            if (shutdownRequested)
            {
                WaitForExit(process, TimeSpan.FromSeconds(10));
                if (!IsSameLiveProcess(recoveryState))
                {
                    TryDeleteFile(addressFile);
                    TryDeleteFile($"{addressFile}.error");
                    return string.Empty;
                }
            }

            WriteState(statePath, recoveryState);
            return " The API may still be running. Recoverable state was retained.";
        }
        catch (Exception exception) when (exception is ApiStartException or IOException
            or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return " The API may still be running, and recoverable state could not be written.";
        }
    }

    private static void DeleteStateForProcess(Process process, string statePath)
    {
        if (!File.Exists(statePath))
            return;

        try
        {
            var state = ReadStateIfPresent(statePath);
            if (state is not null
                && state.ProcessId == process.Id
                && (HasExited(process)
                    || GetProcessStartTime(process) != state.ProcessStartTime))
                DeleteState(statePath);
        }
        catch (ApiStartException)
        {
            throw;
        }
    }

    private static void DeleteState(string statePath)
    {
        try
        {
            File.Delete(statePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ApiStartException($"Could not remove stale Cylon API state: {exception.Message}");
        }
    }

    private static string GetCompletedOutput(Task<string> outputTask) =>
        outputTask.IsCompletedSuccessfully ? outputTask.Result : string.Empty;

    private static string? GetProcessStartTime(Process process)
    {
        if (OperatingSystem.IsLinux())
            return ReadLinuxProcessStartTime(process.Id);

        return $"windows:{process.StartTime.ToUniversalTime().Ticks}";
    }

    internal static string? ReadLinuxProcessStartTime(int processId)
    {
        string stat;
        try
        {
            stat = File.ReadAllText($"/proc/{processId}/stat");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        var closingParenthesis = stat.LastIndexOf(')');
        if (closingParenthesis < 0)
            throw new InvalidOperationException($"Could not read the start time for process {processId}.");

        var fields = stat[(closingParenthesis + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length <= 19)
            throw new InvalidOperationException($"Could not read the start time for process {processId}.");

        return $"linux:{fields[19]}";
    }

    private static bool ProcessHasExited(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static bool IsValidProcessStartTime(string value)
    {
        var prefix = OperatingSystem.IsLinux() ? "linux:" : "windows:";
        return value.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(value[prefix.Length..], out var startTime)
            && startTime > 0;
    }

    private static bool IsValidAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address)
        && address.Scheme == Uri.UriSchemeHttp
        && address.Host == "127.0.0.1"
        && address.Port is > 0 and <= 65535
        && address.AbsolutePath == "/"
        && string.IsNullOrEmpty(address.UserInfo)
        && string.IsNullOrEmpty(address.Query)
        && string.IsNullOrEmpty(address.Fragment);

    private static bool IsValidStartupFileName(string value) =>
        string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal)
        && value.StartsWith("api-startup-", StringComparison.Ordinal)
        && value.EndsWith(".address", StringComparison.Ordinal);

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal sealed record ApiState(
        int ProcessId,
        string ProcessStartTime,
        string? Address,
        string ControlToken,
        string? StartupAddressFile = null,
        string? ProcessNamespace = null);

    private enum ProcessStatus
    {
        Running,
        Exited,
        Unverifiable
    }
}

internal sealed class ApiStartException(string message) : Exception(message);
