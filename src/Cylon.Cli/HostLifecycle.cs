using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace Cylon.Cli;

internal static class HostLifecycle
{
    private static string DirectoryPath => Environment.GetEnvironmentVariable("CYLON_HOME") is { Length: > 0 } path
        ? Path.GetFullPath(path) : HostOwnership.DefaultDirectory;
    private static string EndpointPath => Path.Combine(DirectoryPath, "host-endpoint");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    public static string Start()
    {
        if (Request("status") is { } existingHost)
            return $"Cylon host is ready (process {existingHost.ProcessId}).";
        var executable = Environment.ProcessPath ?? throw new ApiStartException("Cannot locate the CLI executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--host-process");
        using var process = Process.Start(start) ?? throw new ApiStartException("Could not start the Cylon host.");
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < Deadline)
        {
            if (Request("status") is { } host)
                return $"Cylon host is ready (process {host.ProcessId}).";
            Thread.Sleep(50);
        }
        throw new ApiStartException("The Cylon host did not become ready within 10 seconds.");
    }

    public static string Status()
    {
        if (Request("status") is not null) return "Cylon host is running.";
        if (HostOwnership.Discover(DirectoryPath) is not null)
            throw new ApiStartException("Cylon host is unavailable or starting.");
        return "Cylon host is not running.";
    }

    public static string Stop()
    {
        var host = Request("stop");
        if (host is null)
        {
            if (HostOwnership.Discover(DirectoryPath) is not null)
                throw new ApiStartException("Cylon host did not respond to the shutdown request.");
            return "Cylon host is not running.";
        }
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < Deadline)
        {
            if (HostOwnership.Discover(DirectoryPath) != host.Value.Identity)
                return "Cylon host stopped.";
            Thread.Sleep(50);
        }
        throw new ApiStartException("The Cylon host did not stop within 10 seconds.");
    }

    private readonly record struct HostResponse(Guid Identity, int ProcessId);

    private static HostResponse? Request(string command)
    {
        // A discovery result is only a hint until the owner echoes its identity.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var identity = HostOwnership.Discover(DirectoryPath);
            if (identity is null) return null;
            try
            {
                if (!int.TryParse(File.ReadAllText(EndpointPath), out var port) || port is < 1 or > 65535)
                    continue;
                using var client = new TcpClient();
                client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
                client.ReceiveTimeout = 500;
                client.SendTimeout = 500;
                using var stream = client.GetStream();
                using var writer = new StreamWriter(stream) { AutoFlush = true };
                using var reader = new StreamReader(stream);
                writer.WriteLine($"{identity:D} {command}");
                var response = reader.ReadLine()?.Split(' ');
                if (response is { Length: 2 } && response[0] == identity.Value.ToString("D")
                    && int.TryParse(response[1], out var processId) && processId > 0)
                    return new HostResponse(identity.Value, processId);
            }
            catch (Exception exception) when (exception is IOException or SocketException or TimeoutException or UnauthorizedAccessException) { }
            Thread.Sleep(50);
        }
        return null;
    }

    public static int Run()
    {
        using var ownership = HostOwnership.TryAcquire(DirectoryPath);
        if (ownership is null) return 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        File.WriteAllText(EndpointPath, ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
        File.WriteAllText(Path.Combine(DirectoryPath, "host-pid"), Environment.ProcessId.ToString());
        while (true)
        {
            using var client = listener.AcceptTcpClient();
            client.ReceiveTimeout = 1000;
            client.SendTimeout = 1000;
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                using var writer = new StreamWriter(stream) { AutoFlush = true };
                var request = reader.ReadLine();
                if (request == $"{ownership.Identity:D} status" || request == $"{ownership.Identity:D} stop")
                {
                    writer.WriteLine($"{ownership.Identity:D} {Environment.ProcessId}");
                    if (request.EndsWith(" stop", StringComparison.Ordinal)) break;
                }
            }
            catch (IOException) { }
        }
        return 0;
    }
}
