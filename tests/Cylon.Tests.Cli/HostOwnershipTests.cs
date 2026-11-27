using Cylon.Cli;
using System.Diagnostics;

namespace Cylon.Tests.Cli;

public class HostOwnershipTests
{
    [Fact]
    public async Task Other_process_owns_lock_until_it_exits()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-ownership-tests", Guid.NewGuid().ToString("N"));
        var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
        var probe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../HostOwnershipProbe/bin", configuration, "net10.0/HostOwnershipProbe.dll"));
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(directory);
        using var process = Process.Start(start)!;
        try
        {
            var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(Guid.TryParse(line, out var identity), "The probe did not report its identity.");
            Assert.Null(HostOwnership.TryAcquire(directory));
            Assert.Equal(identity, HostOwnership.Discover(directory));
            process.Kill();
            await process.WaitForExitAsync();
            Assert.Null(HostOwnership.Discover(directory));
            using var replacement = HostOwnership.TryAcquire(directory);
            Assert.NotNull(replacement);
            Assert.NotEqual(identity, replacement.Identity);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            await process.WaitForExitAsync();
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Concurrent_candidates_select_one_owner_and_recover_after_release()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cylon-ownership-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var candidates = Enumerable.Range(0, 16)
                .AsParallel()
                .Select(_ => HostOwnership.TryAcquire(directory))
                .ToArray();
            var owner = Assert.Single(candidates.OfType<HostOwnership>());
            Assert.Equal(owner.Identity, HostOwnership.Discover(directory));
            owner.Dispose();
            Assert.Null(HostOwnership.Discover(directory));
            using var replacement = HostOwnership.TryAcquire(directory);
            Assert.NotNull(replacement);
            Assert.NotEqual(owner.Identity, replacement.Identity);
            Assert.Equal(replacement.Identity, HostOwnership.Discover(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
