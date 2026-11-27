using System.Diagnostics;

namespace Cylon.Tests.Cli;

public class HostLifecycleTests
{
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
    public async Task Concurrent_starts_discover_one_host()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Run(directory, "start")));
            Assert.All(results, result => Assert.Contains("ready", result));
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

    private static async Task<string> Run(string directory, string command)
    {
        var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
        var cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Cylon.Cli/bin", configuration, "net10.0/Cylon.Cli.dll"));
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(cli);
        start.ArgumentList.Add(command);
        start.Environment["CYLON_HOME"] = Path.Combine(directory, "data");
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }
}
