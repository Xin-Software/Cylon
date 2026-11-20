namespace Cylon.Cli;

internal static class SkillInstaller
{
    public static string[] Install(string workingDirectory, bool withExtraSkills)
    {
        var cylonPath = InstallGroup(workingDirectory, "cylon");
        return withExtraSkills
            ? [cylonPath, InstallGroup(workingDirectory, "engineering"), InstallGroup(workingDirectory, "productivity")]
            : [cylonPath];
    }

    private static string InstallGroup(string workingDirectory, string group)
    {
        var sourceDirectory = Path.Combine(AppContext.BaseDirectory, "skills", group);
        var bundlePath = Path.Combine(".agents", "skills", group);
        var destinationDirectory = Path.Combine(workingDirectory, bundlePath);

        try
        {
            foreach (var source in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.Combine(bundlePath, Path.GetRelativePath(sourceDirectory, source));
                var directory = GetDestinationDirectory(workingDirectory, Path.GetDirectoryName(relativePath)!);
                var destination = Path.Combine(directory, Path.GetFileName(relativePath));
                if (File.Exists(destination))
                    continue;

                InstallFile(source, destination);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InitializationException($"Could not install Cylon skills at '{destinationDirectory}': {exception.Message}");
        }

        return destinationDirectory;
    }

    private static string GetDestinationDirectory(string workingDirectory, string relativeDirectory)
    {
        var path = workingDirectory;
        foreach (var component in relativeDirectory.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, component);
            var directory = Directory.CreateDirectory(path);
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Skill directory '{path}' is a link.");
        }

        return path;
    }

    private static void InstallFile(string source, string destination)
    {
        var directory = Path.GetDirectoryName(destination)!;
        var temporaryPath = Path.Combine(directory, $".cylon-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temporaryPath);
            File.Move(temporaryPath, destination);
        }
        catch (IOException) when (File.Exists(destination))
        {
            // Another init installed this file first.
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
