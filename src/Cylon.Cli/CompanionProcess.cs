using System.Diagnostics;

namespace Cylon.Cli;

internal static class CompanionProcess
{
    public static ProcessStartInfo Create(string assemblyPath, string? runtimeOverride = null)
    {
#if CYLON_STANDALONE
        var program = Path.ChangeExtension(assemblyPath, OperatingSystem.IsWindows() ? ".exe" : null);
#else
        var program = runtimeOverride ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
#endif
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Path.GetDirectoryName(assemblyPath)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
#if !CYLON_STANDALONE
        start.ArgumentList.Add(assemblyPath);
#endif
        return start;
    }
}
