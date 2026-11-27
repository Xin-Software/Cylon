using Cylon.Cli;
using System.Net;
using System.Net.Sockets;

if (args is ["--fake-api" or "--fake-api-no-stop"])
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
    var addressFile = Environment.GetEnvironmentVariable("Cylon__Api__AddressFile")!;
    var temporary = addressFile + ".tmp";
    await File.WriteAllTextAsync(temporary, address);
    File.Move(temporary, addressFile);
    while (true)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        var request = await reader.ReadLineAsync();
        string line;
        do { line = await reader.ReadLineAsync(); } while (!string.IsNullOrEmpty(line));
        var stop = request!.StartsWith("POST ", StringComparison.Ordinal);
        var ready = File.Exists(Environment.GetEnvironmentVariable("CYLON_TEST_FAKE_RELEASE"));
        var status = stop ? "202 Accepted" : ready ? "200 OK" : "503 Service Unavailable";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        if (stop && args[0] != "--fake-api-no-stop") break;
    }
    return 0;
}

if (Environment.GetEnvironmentVariable("CYLON_TEST_USER_CONTROL") is { } testProfile)
{
    if (args is ["--host-process", ..] && Environment.GetEnvironmentVariable("CYLON_TEST_LAUNCH_GATE") is { } gate)
    {
        await File.WriteAllTextAsync(gate + ".paused", "");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!File.Exists(gate + ".released"))
            await Task.Delay(25, timeout.Token);
    }

    if (Environment.GetEnvironmentVariable("CYLON_TEST_ACCOUNT_CONTROL") == "1")
    {
        var controlDirectory = HostOwnership.DefaultDirectory;
        testProfile = Path.Combine(testProfile, Path.GetRelativePath(Path.GetPathRoot(controlDirectory)!, controlDirectory));
    }

    HostLifecycle.UserControlDirectory = testProfile;
    HostLifecycle.TestHostApiPort = 0;
    ApiStarter.TestHostApiRuntime = Environment.GetEnvironmentVariable("CYLON_TEST_HOST_API_RUNTIME") ?? "dotnet";
    if (Environment.GetEnvironmentVariable("CYLON_TEST_API_START_GATE") is { } apiGate)
        HostLifecycle.TestAfterApiStart = () =>
        {
            File.WriteAllText(apiGate + ".paused", "");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (!File.Exists(apiGate + ".released") && DateTime.UtcNow < deadline) Thread.Sleep(25);
        };
    return Cylon.Cli.Program.Main(args);
}

if (args.Length == 2 && args[1] == "legacy-client")
{
    var identity = File.ReadAllText(Path.Combine(args[0], "host-identity"));
    var port = int.Parse(File.ReadAllText(Path.Combine(args[0], "host-endpoint")));
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, port);
    using var stream = client.GetStream();
    using var reader = new StreamReader(stream);
    using var writer = new StreamWriter(stream) { AutoFlush = true };
    await writer.WriteLineAsync($"{identity} stop");
    return await reader.ReadLineAsync() == identity ? 0 : 1;
}

using var ownership = HostOwnership.TryAcquire(args[0]);
if (ownership is null)
    return 1;
if (args.Length == 2 && args[1] == "unpublished-identity")
{
    File.Delete(Path.Combine(args[0], "host-identity"));
    Console.WriteLine("ready");
    Console.Out.Flush();
    await Task.Delay(Timeout.InfiniteTimeSpan);
    return 0;
}

if (args.Length == 2 && args[1] is "legacy-host" or "incomplete-status" or "delayed-endpoint")
{
    if (args[1] == "delayed-endpoint")
    {
        Console.WriteLine("locked");
        Console.Out.Flush();
        Console.ReadLine();
    }

    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    File.WriteAllText(Path.Combine(args[0], "host-endpoint"), ((IPEndPoint)listener.LocalEndpoint).Port.ToString());
    File.WriteAllText(Path.Combine(args[0], "host-pid"), Environment.ProcessId.ToString());
    Console.WriteLine("ready");
    Console.Out.Flush();
    while (true)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { AutoFlush = true };
        var request = await reader.ReadLineAsync();
        if (args[1] == "incomplete-status")
        {
            try
            {
                foreach (var character in ownership.Identity.ToString("D"))
                {
                    await writer.WriteAsync(character);
                    await Task.Delay(TimeSpan.FromMilliseconds(350));
                }
            }
            catch (IOException) { }
            continue;
        }

        if (request == $"{ownership.Identity:D} status" || request == $"{ownership.Identity:D} stop")
        {
            await writer.WriteLineAsync(ownership.Identity.ToString("D"));
            if (request.EndsWith(" stop", StringComparison.Ordinal)) break;
        }
    }
    return 0;
}
Console.WriteLine(ownership.Identity);
Console.Out.Flush();
Console.ReadLine();
return 0;
