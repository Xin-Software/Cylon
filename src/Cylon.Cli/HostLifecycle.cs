using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Cylon.Cli;

internal static class HostLifecycle
{
    internal static string? UserControlDirectory { private get; set; }
    internal static int? TestHostApiPort { private get; set; }
    internal static Action? TestAfterApiStart { private get; set; }

    private static string DirectoryPath => UserControlDirectory ?? HostOwnership.DefaultDirectory;
    private static string EndpointPath => Path.Combine(DirectoryPath, HostOwnership.EndpointFileName);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const int LaunchCancelledExitCode = 3;

    internal static bool TryParsePort(string? text, out int port) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    public static string Start()
    {
        using var deadline = new CancellationTokenSource(Deadline);
        if (Request("status", deadline.Token) is { } existingIdentity)
            return Ready(existingIdentity, deadline.Token);
        using var process = Launch(deadline.Token);
        while (!deadline.IsCancellationRequested)
        {
            if (Request("status", deadline.Token) is { } identity)
                return Ready(identity, deadline.Token);
            if (process is { HasExited: true, ExitCode: LaunchCancelledExitCode }
                && !HostOwnership.DiscoverState(DirectoryPath).IsHeld)
                throw new ApiStartException("Cylon host start was cancelled.");
            deadline.Token.WaitHandle.WaitOne(50);
        }
        throw new ApiStartException("The Cylon host did not become ready within 10 seconds.");
    }

    public static string? StartHostApi() => ApiRequest(null, "start-api", allowLegacy: true);

    public static string? HostApiStatus() =>
        ApiRequest(null, "status-api", TimeSpan.FromSeconds(5), allowLegacy: true);

    public static string? TelemetryStatus()
    {
        try { return ApiRequest(null, "status-telemetry", TimeSpan.FromSeconds(2), allowLegacy: true); }
        catch (ApiStartException) { return "Telemetry storage status is unavailable."; }
    }

    public static string ControlTelemetryStorage(string action) => ApiRequest(null, $"{action}-telemetry")!;

    public static string ControlWriter(string action) => ApiRequest(null, $"{action}-writer")!;

    public static string ControlCollector(string action) => ApiRequest(null, $"{action}-collector")!;

    public static string ControlApi(string? workingDirectory, string action) => ApiRequest(workingDirectory, $"{action}-api")!;

    private static string? ApiRequest(string? workingDirectory, string command, TimeSpan? timeout = null, bool allowLegacy = false)
    {
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(60));
        var identity = Request("status", deadline.Token)
            ?? throw new ApiStartException("The Cylon host is unavailable.");
        try
        {
            if (!TryParsePort(File.ReadAllText(EndpointPath), out var port))
                throw new ApiStartException("The Cylon host endpoint is invalid.");
            using var client = new TcpClient();
            client.ConnectAsync(IPAddress.Loopback, port, deadline.Token).AsTask().GetAwaiter().GetResult();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            var directory = Convert.ToBase64String(Encoding.UTF8.GetBytes(workingDirectory ?? ""));
            var request = Encoding.UTF8.GetBytes($"{identity:D} {command} {directory}\n");
            stream.WriteAsync(request, deadline.Token).AsTask().GetAwaiter().GetResult();
            var response = reader.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
            if (response is null && allowLegacy) return null;
            var prefix = $"{identity:D} ";
            if (response is null || !response.StartsWith(prefix, StringComparison.Ordinal))
                throw new ApiStartException("The Cylon host did not respond to the API start request.");
            var fields = response[prefix.Length..].Split(' ', 2);
            if (fields.Length != 2)
                throw new ApiStartException("The Cylon host returned an invalid API start response.");
            var message = Encoding.UTF8.GetString(Convert.FromBase64String(fields[1]));
            if (fields[0] != "ok") throw new ApiStartException(message);
            return message;
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException
            or FormatException or UnauthorizedAccessException)
        {
            throw new ApiStartException($"Could not request API start from the Cylon host: {exception.Message}");
        }
    }

    private static Process? Launch(CancellationToken deadline)
    {
        using var gate = LockLaunch(deadline);
        if (HostOwnership.DiscoverState(DirectoryPath).IsHeld)
            return null;

        // Concurrent start commands can share a permit. Only one child can claim it.
        var permit = ReadPermit(gate);
        if (permit is null)
        {
            permit = Guid.NewGuid();
            gate.SetLength(0);
            gate.Write(permit.Value.ToByteArray());
            gate.Flush();
        }

        var executable = Environment.ProcessPath ?? throw new ApiStartException("Cannot locate the CLI executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--host-process");
        start.ArgumentList.Add(permit.Value.ToString("D"));
        return Process.Start(start) ?? throw new ApiStartException("Could not start the Cylon host.");
    }

    private static FileStream LockLaunch(CancellationToken deadline)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "host-launch.lock");
        while (!deadline.IsCancellationRequested)
        {
            if (HostOwnership.TryOpenLock(path) is { } gate)
                return gate;
            deadline.WaitHandle.WaitOne(50);
        }
        throw new ApiStartException("Cylon host launch coordination timed out.");
    }

    private static Guid? ReadPermit(FileStream gate)
    {
        if (gate.Length != 16)
            return null;

        Span<byte> bytes = stackalloc byte[16];
        gate.Position = 0;
        gate.ReadExactly(bytes);
        return new Guid(bytes);
    }

    public static string Status()
    {
        using var deadline = new CancellationTokenSource(Deadline);
        if (Request("status", deadline.Token) is not null) return "Cylon host is running.";
        if (HostOwnership.DiscoverState(DirectoryPath).IsHeld)
            throw new ApiStartException("Cylon host is unavailable or starting.");
        return "Cylon host is not running.";
    }

    public static string Stop()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!Directory.Exists(DirectoryPath))
            return "Cylon host is not running.";

        using var gate = LockLaunch(deadline.Token);
        var cancelledLaunch = ReadPermit(gate).HasValue;
        gate.SetLength(0);
        Guid? identity = null;
        while (!deadline.IsCancellationRequested)
        {
            identity = Request("stop", deadline.Token);
            if (identity.HasValue)
                break;
            if (!HostOwnership.DiscoverState(DirectoryPath).IsHeld)
                return cancelledLaunch ? "Cylon host start was cancelled." : "Cylon host is not running.";
            deadline.Token.WaitHandle.WaitOne(50);
        }

        if (identity is null)
            throw new ApiStartException("Cylon host did not respond to the shutdown request.");

        while (!deadline.IsCancellationRequested)
        {
            var (isHeld, currentIdentity) = HostOwnership.DiscoverState(DirectoryPath);
            if (!isHeld || currentIdentity.HasValue && currentIdentity != identity)
            {
                CheckStopResult(identity.Value);
                return "Cylon host stopped.";
            }
            deadline.Token.WaitHandle.WaitOne(50);
        }
        throw new ApiStartException("The Cylon host did not stop within 15 seconds.");
    }

    private static string StopResultPath(Guid identity)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString("D")));
        return Path.Combine(DirectoryPath, $"host-stop-{Convert.ToHexString(hash)}");
    }

    private static void CheckStopResult(Guid identity)
    {
        var path = StopResultPath(identity);
        if (!File.Exists(path)) return; // Older hosts do not publish a shutdown result.
        try
        {
            var result = File.ReadAllText(path);
            File.Delete(path);
            if (result == "ok") return;
            if (result.StartsWith("error\n", StringComparison.Ordinal))
                throw new ApiStartException(result[6..]);
            throw new ApiStartException("The Cylon host could not confirm service shutdown.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ApiStartException($"Could not read the Cylon host shutdown result: {exception.Message}");
        }
    }

    private static string Ready(Guid identity, CancellationToken deadline)
    {
        try
        {
            if (int.TryParse(File.ReadAllText(Path.Combine(DirectoryPath, "host-pid")), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
                && pid > 0 && Request("status", deadline) == identity)
                return $"Cylon host is ready (process {pid}).";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return "Cylon host is ready.";
    }

    private static Guid? Request(string command, CancellationToken deadline)
    {
        // A discovery result is only a hint until the owner echoes its identity.
        for (var attempt = 0; attempt < 3 && !deadline.IsCancellationRequested; attempt++)
        {
            var identity = HostOwnership.Discover(DirectoryPath);
            if (identity is null) return null;
            try
            {
                if (!TryParsePort(File.ReadAllText(EndpointPath), out var port))
                    continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
                if (VerifyResponseAsync(port, identity.Value, command, timeout.Token).GetAwaiter().GetResult())
                    return identity;
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException) { }
            deadline.WaitHandle.WaitOne(50);
        }
        return null;
    }

    private static async Task<bool> VerifyResponseAsync(int port, Guid identity, string command, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        var request = Encoding.UTF8.GetBytes($"{identity:D} {command}\n");
        await stream.WriteAsync(request, cancellationToken);
        return await reader.ReadLineAsync(cancellationToken) == identity.ToString("D");
    }

    private static HostOwnership? ClaimLaunch(Guid permit)
    {
        using var deadline = new CancellationTokenSource(Deadline);
        using var gate = LockLaunch(deadline.Token);
        if (ReadPermit(gate) != permit)
            return null;

        gate.SetLength(0);
        return HostOwnership.TryAcquire(DirectoryPath);
    }

    public static async Task<int> RunAsync(Guid permit)
    {
        using var ownership = ClaimLaunch(permit);
        if (ownership is null) return LaunchCancelledExitCode;
        var resultPath = StopResultPath(ownership.Identity);
        var resultOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            resultOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var resultFile = new StreamWriter(resultPath, resultOptions)) resultFile.Write("pending");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        File.WriteAllText(Path.Combine(DirectoryPath, "host-pid"), Environment.ProcessId.ToString());
        File.WriteAllText(EndpointPath, ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var hostApiStateDirectory = Path.Combine(DirectoryPath, "api");
        var hostDataDirectory = Environment.GetEnvironmentVariable("CYLON_HOME");
        var dataDirectory = string.IsNullOrWhiteSpace(hostDataDirectory) ? DirectoryPath : Path.GetFullPath(hostDataDirectory);
        HostDiagnosticLog.Write(dataDirectory, $"Host process {Environment.ProcessId} started.");
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            HostDiagnosticLog.Write(dataDirectory, $"Unhandled host exception: {args.ExceptionObject}");
        var hostDatabase = Path.Combine(dataDirectory, "api", "work-items.sqlite");
        using var telemetry = new TelemetryStorageService(dataDirectory);
        var services = new Dictionary<string, ApiStarter.TrackedApi?>(pathComparer)
        {
            [hostDatabase] = null
        };
        var workers = new Dictionary<string, Task>(pathComparer);
        var gates = new Dictionary<string, SemaphoreSlim>(pathComparer);
        var disabled = new HashSet<string>(pathComparer);
        var failuresByDatabase = new Dictionary<string, string>(pathComparer);
        var failureAttempts = new Dictionary<string, int>(pathComparer);
        SemaphoreSlim Gate(string databasePath)
        {
            lock (services)
            {
                if (!gates.TryGetValue(databasePath, out var gate))
                    gates.Add(databasePath, gate = new SemaphoreSlim(1, 1));
                return gate;
            }
        }
        using var supervisionStop = new CancellationTokenSource();
        var telemetryWorker = telemetry.Supervise(supervisionStop.Token);
        string StartApiService(string? repository, string databasePath)
        {
            void Capture(ApiStarter.TrackedApi tracked)
            {
                lock (services) services[databasePath] = tracked;
            }
            ApiStarter.ApiState? Expected()
            {
                lock (services) return services[databasePath]?.State;
            }

            if (repository is not null)
                return ApiStarter.Start(repository, supervisionStop.Token, Capture, Expected, DirectoryPath);

            var configuredPort = Environment.GetEnvironmentVariable("CYLON_API_PORT");
            var port = TestHostApiPort ?? 5280;
            if (configuredPort is not null && !TryParsePort(configuredPort, out port))
                throw new ApiStartException("CYLON_API_PORT must be a port from 1 through 65535.");
            return ApiStarter.StartHostApi(databasePath, hostApiStateDirectory, port, supervisionStop.Token, Capture, Expected, DirectoryPath);
        }

        void StartWorker(string? repository, string databasePath)
        {
            lock (services)
            {
                if (workers.TryGetValue(databasePath, out var existing) && !existing.IsCompleted) return;
                workers.Remove(databasePath);
                workers.Add(databasePath, Task.Run(async () =>
                {
                    var recoveryDelayElapsed = false;
                    while (!supervisionStop.IsCancellationRequested)
                    {
                        try { await Task.Delay(TimeSpan.FromSeconds(1), supervisionStop.Token); }
                        catch (OperationCanceledException) { break; }
                        try { await Gate(databasePath).WaitAsync(supervisionStop.Token); }
                        catch (OperationCanceledException) { break; }
                        try
                        {
                            lock (services)
                                if (disabled.Contains(databasePath) || failureAttempts.GetValueOrDefault(databasePath) >= 3)
                                    continue;
                            string? address = null;
                            string? statusFailure = null;
                            ApiStarter.ApiState? expected;
                            lock (services) expected = services[databasePath]?.State;
                            try
                            {
                                if (expected is not null && (repository is not null || expected.Address is not null))
                                    address = ApiStarter.StatusDatabase(databasePath, supervisionStop.Token, () => expected,
                                        repository is null ? hostApiStateDirectory : null);
                            }
                            catch (Exception exception) when (exception is ApiStartException or InitializationException)
                            {
                                statusFailure = exception.Message;
                                address = null;
                            }
                            if (address is null)
                            {
                                if (expected is not null && (repository is not null || expected.Address is not null))
                                {
                                    lock (services)
                                        if (failureAttempts.GetValueOrDefault(databasePath) == 0)
                                            failuresByDatabase[databasePath] = statusFailure ?? "The API is no longer available.";
                                    if (repository is null && !recoveryDelayElapsed)
                                    {
                                        recoveryDelayElapsed = true;
                                        continue;
                                    }
                                }
                                StartApiService(repository, databasePath);
                            }
                            recoveryDelayElapsed = false;
                            lock (services) failureAttempts[databasePath] = 0;
                        }
                        catch (Exception exception) when (exception is ApiStartException or InitializationException or OperationCanceledException)
                        {
                            lock (services)
                            {
                                failuresByDatabase[databasePath] = exception.Message;
                                failureAttempts[databasePath] = failureAttempts.GetValueOrDefault(databasePath) + 1;
                            }
                        }
                        finally { Gate(databasePath).Release(); }
                    }
                }));
            }
        }
        try { services[hostDatabase] = ApiStarter.FindTrackedHostApi(hostApiStateDirectory); }
        catch (ApiStartException exception) { failuresByDatabase[hostDatabase] = exception.Message; }
        StartWorker(null, hostDatabase);
        var requests = new List<Task>();
        async Task HandleClient(TcpClient client)
        {
            using (client)
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                var request = await reader.ReadLineAsync(timeout.Token);
                if (request == $"{ownership.Identity:D} telemetry-lease")
                {
                    await telemetry.ServeLease(stream, ownership.Identity, supervisionStop.Token);
                    return;
                }
                var controlPrefix = $"{ownership.Identity:D} ";
                if (request is not null && request.StartsWith(controlPrefix, StringComparison.Ordinal))
                {
                    var command = request[controlPrefix.Length..];
                    if (command is "status-telemetry " or "stop-telemetry " or "restart-telemetry " or "stop-collector " or "restart-collector " or "stop-writer " or "restart-writer ")
                    {
                        HostDiagnosticLog.Write(dataDirectory, $"Received telemetry command '{command.Trim()}'.");
                        string result;
                        var outcome = "ok";
                        try
                        {
                            result = command == "status-telemetry "
                                ? await telemetry.Status(supervisionStop.Token)
                                : command.EndsWith("writer ", StringComparison.Ordinal)
                                    ? await telemetry.ControlWriter(command == "restart-writer ", supervisionStop.Token)
                                : command.EndsWith("collector ", StringComparison.Ordinal)
                                    ? await telemetry.ControlCollector(command == "restart-collector ", supervisionStop.Token)
                                    : await telemetry.Control(command == "restart-telemetry ", supervisionStop.Token);
                        }
                        catch (ApiStartException exception)
                        {
                            HostDiagnosticLog.Write(dataDirectory, $"Telemetry command failed: {exception}");
                            result = exception.Message;
                            outcome = "error";
                        }
                        catch (Exception exception)
                        {
                            HostDiagnosticLog.Write(dataDirectory, $"Telemetry command threw: {exception}");
                            throw;
                        }
                        HostDiagnosticLog.Write(dataDirectory, $"Telemetry command completed with outcome '{outcome}'.");
                        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(result));
                        await stream.WriteAsync(Encoding.UTF8.GetBytes($"{ownership.Identity:D} {outcome} {encoded}\n"), supervisionStop.Token);
                        return;
                    }
                }
                var apiPrefix = $"{ownership.Identity:D} start-api ";
                var stopPrefix = $"{ownership.Identity:D} stop-api ";
                var statusPrefix = $"{ownership.Identity:D} status-api ";
                var restartPrefix = $"{ownership.Identity:D} restart-api ";
                var action = request?.StartsWith(statusPrefix, StringComparison.Ordinal) == true ? "status"
                    : request?.StartsWith(stopPrefix, StringComparison.Ordinal) == true ? "stop"
                    : request?.StartsWith(restartPrefix, StringComparison.Ordinal) == true ? "restart" : "start";
                if (action == "status") apiPrefix = statusPrefix;
                if (action == "stop") apiPrefix = stopPrefix;
                if (action == "restart") apiPrefix = restartPrefix;
                if (request is not null && request.StartsWith(apiPrefix, StringComparison.Ordinal))
                {
                    string result = string.Empty;
                    string outcome;
                    string? repository = null;
                    string? databasePath = null;
                    try
                    {
                        var directory = Encoding.UTF8.GetString(Convert.FromBase64String(request[apiPrefix.Length..]));
                        repository = directory.Length == 0 ? null : directory;
                        databasePath = repository is null ? hostDatabase : RepositoryInitializer.ResolveDatabasePath(repository);
                        if (action == "status")
                        {
                            lock (services)
                            {
                                result = failuresByDatabase.TryGetValue(databasePath, out var failure)
                                    ? $"API most recent failure: {failure}" : "API has no recorded failures.";
                                if (disabled.Contains(databasePath)) result = "API is stopped.\n" + result;
                            }
                            if (repository is null && !result.StartsWith("API is stopped.", StringComparison.Ordinal))
                            {
                                string? address = null;
                                try
                                {
                                    address = ApiStarter.StatusDatabase(databasePath, supervisionStop.Token,
                                        () => { lock (services) return services[databasePath]?.State; }, hostApiStateDirectory);
                                }
                                catch (Exception exception) when (exception is ApiStartException or InitializationException) { }
                                var state = address is null ? "API is unavailable."
                                    : $"Cylon API is running at '{address}'.";
                                result = state + "\n" + result;
                            }
                        }
                        else
                        {
                            var gate = Gate(databasePath);
                            await gate.WaitAsync(supervisionStop.Token);
                            try
                            {
                                lock (services) services.TryAdd(databasePath, null);
                                if (action != "start")
                                {
                                    ApiStarter.TrackedApi? trackedApi;
                                    lock (services) trackedApi = services[databasePath];
                                    if (trackedApi is null && repository is not null)
                                        throw new ApiStartException("The API is not supervised by this host.");
                                    // False confirms that the tracked process already exited.
                                    // A changed state still fails before supervision is disabled.
                                    if (trackedApi is not null) ApiStarter.StopTracked(trackedApi, rejectReplacement: true);
                                    lock (services) disabled.Add(databasePath);
                                }
                                if (action == "stop") result = "Cylon API stopped.";
                                else
                                {
                                    lock (services)
                                    {
                                        disabled.Remove(databasePath);
                                        failureAttempts[databasePath] = 0;
                                    }
                                    result = StartApiService(repository, databasePath);
                                    TestAfterApiStart?.Invoke();
                                    bool tracked;
                                    lock (services) tracked = services[databasePath] is not null;
                                    if (tracked && !supervisionStop.IsCancellationRequested) StartWorker(repository, databasePath);
                                    if (action == "restart") result = $"Cylon API is ready at '{result}'.";
                                }
                            }
                            finally { gate.Release(); }
                        }
                        outcome = "ok";
                    }
                    catch (Exception exception) when (exception is ApiStartException or InitializationException or FormatException or OperationCanceledException)
                    {
                        if (databasePath is not null && !supervisionStop.IsCancellationRequested)
                        {
                            lock (services) failuresByDatabase[databasePath] = exception.Message;
                            bool tracked;
                            lock (services) tracked = services.TryGetValue(databasePath, out var state) && state is not null;
                            if (tracked) StartWorker(repository, databasePath);
                        }
                        result = exception.Message;
                        outcome = "error";
                    }
                    var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(result));
                    await stream.WriteAsync(Encoding.UTF8.GetBytes($"{ownership.Identity:D} {outcome} {encoded}\n"));
                }
                else if (request == $"{ownership.Identity:D} status" || request == $"{ownership.Identity:D} stop")
                {
                    var response = Encoding.UTF8.GetBytes($"{ownership.Identity:D}\n");
                    await stream.WriteAsync(response, timeout.Token);
                    if (request.EndsWith(" stop", StringComparison.Ordinal)) supervisionStop.Cancel();
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException) { }
        }

        try
        {
            while (!supervisionStop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(supervisionStop.Token);
                requests.RemoveAll(task => task.IsCompleted);
                requests.Add(Task.Run(() => HandleClient(client)));
            }
        }
        catch (OperationCanceledException) { }
        supervisionStop.Cancel();
        using var telemetryStopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var telemetryStop = telemetry.Stop(telemetryStopDeadline.Token);
        Task[] workerSnapshot;
        lock (services) workerSnapshot = workers.Values.ToArray();
        var failures = new List<string>();
        try { await Task.WhenAll(requests.Concat(workerSnapshot)).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { failures.Add("API startup did not stop within three seconds."); }
        KeyValuePair<string, ApiStarter.TrackedApi?>[] remaining;
        lock (services) remaining = services.ToArray();
        var stops = remaining.Select(entry => Task.Run(() =>
        {
            try
            {
                if (entry.Value is not null) ApiStarter.StopTracked(entry.Value);
                return (string?)null;
            }
            catch (Exception exception) when (exception is ApiStartException or InitializationException)
            {
                return $"Could not stop API for '{entry.Key}': {exception.Message}";
            }
        })).ToArray();
        try { await Task.WhenAll(stops).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { failures.Add("Could not stop all APIs within five seconds."); }
        foreach (var stop in stops.Where(task => task.IsCompletedSuccessfully))
            if (stop.Result is { } failure) failures.Add(failure);
        try
        {
            await telemetryWorker.WaitAsync(telemetryStopDeadline.Token);
            if (await telemetryStop.WaitAsync(telemetryStopDeadline.Token) is { } telemetryFailure)
                failures.Add(telemetryFailure);
        }
        catch (OperationCanceledException) { failures.Add("Could not stop telemetry storage within fourteen seconds."); }
        File.WriteAllText(resultPath, failures.Count == 0 ? "ok" : "error\n" + string.Join(" ", failures));
        return 0;
    }
}

internal static class HostDiagnosticLog
{
    private const string Prefix = "[DEBUG-a8f2c9-host-telemetry]";

    public static void Write(string dataDirectory, string message, string fileName = "host-debug.log")
    {
        try
        {
            var directory = Path.Combine(dataDirectory, "telemetry");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, fileName),
                $"{DateTimeOffset.UtcNow:O} {Prefix} {message}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException) { }
    }
}
