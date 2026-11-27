using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace Cylon.Cli;

internal static class HostLifecycle
{
    private static string DirectoryPath => Environment.GetEnvironmentVariable("CYLON_HOME") is { Length: > 0 } path
        ? Path.GetFullPath(path) : HostOwnership.DefaultDirectory;
    private static string EndpointPath => Path.Combine(DirectoryPath, HostOwnership.EndpointFileName);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    public static string Start()
    {
        using var deadline = new CancellationTokenSource(Deadline);
        if (Request("status", deadline.Token) is { } existingIdentity)
            return Ready(existingIdentity, deadline.Token);
        var executable = Environment.ProcessPath ?? throw new ApiStartException("Cannot locate the CLI executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--host-process");
        using var process = Process.Start(start) ?? throw new ApiStartException("Could not start the Cylon host.");
        while (!deadline.IsCancellationRequested)
        {
            if (Request("status", deadline.Token) is { } identity)
                return Ready(identity, deadline.Token);
            deadline.Token.WaitHandle.WaitOne(50);
        }
        throw new ApiStartException("The Cylon host did not become ready within 10 seconds.");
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
        Guid? identity = null;
        while (!deadline.IsCancellationRequested)
        {
            identity = Request("stop", deadline.Token);
            if (identity.HasValue)
                break;
            if (!HostOwnership.DiscoverState(DirectoryPath).IsHeld)
                return "Cylon host is not running.";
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

    public static async Task<int> RunAsync()
    {
        using var ownership = HostOwnership.TryAcquire(DirectoryPath);
        if (ownership is null) return 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        File.WriteAllText(Path.Combine(DirectoryPath, "host-pid"), Environment.ProcessId.ToString());
        File.WriteAllText(EndpointPath, ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                var request = await reader.ReadLineAsync(timeout.Token);
                if (request == $"{ownership.Identity:D} status" || request == $"{ownership.Identity:D} stop")
                {
                    var response = Encoding.UTF8.GetBytes($"{ownership.Identity:D}\n");
                    await stream.WriteAsync(response, timeout.Token);
                    if (request.EndsWith(" stop", StringComparison.Ordinal)) break;
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException) { }
        }
        return 0;
    }
}
