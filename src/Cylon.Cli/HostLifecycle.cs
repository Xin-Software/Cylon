using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace Cylon.Cli;

internal static class HostLifecycle
{
    internal static string? UserControlDirectory { private get; set; }

    private static string DirectoryPath => UserControlDirectory ?? HostOwnership.DefaultDirectory;
    private static string EndpointPath => Path.Combine(DirectoryPath, HostOwnership.EndpointFileName);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const int LaunchCancelledExitCode = 3;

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

    public static string StartApi(string workingDirectory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var identity = Request("status", deadline.Token)
            ?? throw new ApiStartException("The Cylon host is unavailable.");
        try
        {
            var port = int.Parse(File.ReadAllText(EndpointPath));
            using var client = new TcpClient();
            client.ConnectAsync(IPAddress.Loopback, port, deadline.Token).AsTask().GetAwaiter().GetResult();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            var directory = Convert.ToBase64String(Encoding.UTF8.GetBytes(workingDirectory));
            var request = Encoding.UTF8.GetBytes($"{identity:D} start-api {directory}\n");
            stream.WriteAsync(request, deadline.Token).AsTask().GetAwaiter().GetResult();
            var response = reader.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult();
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
        using var deadline = new CancellationTokenSource(Deadline);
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
                return "Cylon host stopped.";
            deadline.Token.WaitHandle.WaitOne(50);
        }
        throw new ApiStartException("The Cylon host did not stop within 10 seconds.");
    }

    private static string Ready(Guid identity, CancellationToken deadline)
    {
        try
        {
            if (int.TryParse(File.ReadAllText(Path.Combine(DirectoryPath, "host-pid")), out var pid)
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
                if (!int.TryParse(File.ReadAllText(EndpointPath), out var port) || port is < 1 or > 65535)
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
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        File.WriteAllText(Path.Combine(DirectoryPath, "host-pid"), Environment.ProcessId.ToString());
        File.WriteAllText(EndpointPath, ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
        var repositories = new HashSet<string>(StringComparer.Ordinal);
        using var supervisionStop = new CancellationTokenSource();
        var supervisor = Task.Run(async () =>
        {
            while (!supervisionStop.IsCancellationRequested)
            {
                string[] snapshot;
                lock (repositories) snapshot = repositories.ToArray();
                foreach (var repository in snapshot)
                {
                    if (supervisionStop.IsCancellationRequested) break;
                    try { ApiStarter.Start(repository, supervisionStop.Token); }
                    catch (Exception exception) when (exception is ApiStartException or InitializationException or OperationCanceledException) { }
                }
                try { await Task.Delay(TimeSpan.FromSeconds(1), supervisionStop.Token); }
                catch (OperationCanceledException) { break; }
            }
        });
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
                var apiPrefix = $"{ownership.Identity:D} start-api ";
                if (request is not null && request.StartsWith(apiPrefix, StringComparison.Ordinal))
                {
                    string result;
                    string outcome;
                    try
                    {
                        var repository = Encoding.UTF8.GetString(Convert.FromBase64String(request[apiPrefix.Length..]));
                        lock (repositories) repositories.Add(repository);
                        result = ApiStarter.Start(repository, supervisionStop.Token);
                        outcome = "ok";
                    }
                    catch (Exception exception) when (exception is ApiStartException or InitializationException or FormatException or OperationCanceledException)
                    {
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
        try { await Task.WhenAll(requests.Append(supervisor)).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { }
        string[] remaining;
        lock (repositories) remaining = repositories.ToArray();
        var stops = remaining.Select(repository => Task.Run(() =>
        {
            try { ApiStarter.Stop(repository); }
            catch (Exception exception) when (exception is ApiStartException or InitializationException) { }
        }));
        try { await Task.WhenAll(stops).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
        return 0;
    }
}
