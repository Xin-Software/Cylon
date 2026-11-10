using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Application.Auditing;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Application.WorkActors;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Cli;

internal static class RepositoryInitializer
{
    private const string ExcludeRule = "/.cylon/";
    private const string DatabaseRelativePath = ".cylon/work-items.sqlite";

    public static string Initialize(string workingDirectory, bool provisionDefaultHuman = true)
    {
        var repository = ResolveRepository(workingDirectory);

        var excludePath = GetGitPath(repository.MainRoot, "info/exclude");
        AddExcludeRule(excludePath);
        VerifyIgnoredPaths(repository.MainRoot);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(repository.DatabasePath)!);
            SqliteDatabaseInitializer.Initialize(repository.DatabasePath);
            if (provisionDefaultHuman)
            {
                EnsureDefaultHuman(repository.DatabasePath);
                EnsureDefaultBrowserActorSelection(repository.DatabasePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or SqliteException)
        {
            throw new InitializationException($"Database initialization failed: {exception.Message}");
        }

        return repository.DatabasePath;
    }

    private static void EnsureDefaultHuman(string databasePath)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSqlitePersistence(databasePath);
        services.AddScoped<IAfterCommitActions, AfterCommitActions>();
        services.AddApplicationFrameworkServices()
            .AddApplicationFrameworkMiddleware()
            .AddCommandHandlersFromAssembly(typeof(CreateWorkActorHandler).Assembly)
            .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var result = scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<EnsureDefaultHumanCommand, WorkActorIdResponse>(new EnsureDefaultHumanCommand())
            .GetAwaiter().GetResult();
        if (result.IsFailure)
            throw new InitializationException($"Default Human provisioning failed: {result.Error?.Message}");
    }

    private static void EnsureDefaultBrowserActorSelection(string databasePath)
    {
        var configPath = Path.Combine(Path.GetDirectoryName(databasePath)!, "config.json");
        JsonObject configuration;
        try
        {
            configuration = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject
                ?? throw new JsonException("The repository configuration must be a JSON object.");
        }
        catch (FileNotFoundException)
        {
            configuration = new JsonObject();
        }
        catch (DirectoryNotFoundException)
        {
            configuration = new JsonObject();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException)
        {
            throw new InitializationException($"Repository configuration update failed: {exception.Message}");
        }

        if (configuration.ContainsKey("browserActorId"))
            return;

        configuration["browserActorId"] =
            EnsureDefaultHumanHandler.DefaultHumanActorId.ToString("D");
        var temporaryPath = Path.Combine(Path.GetDirectoryName(configPath)!, $".config-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, configuration.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true
            }));
            File.Move(temporaryPath, configPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException)
        {
            throw new InitializationException($"Repository configuration update failed: {exception.Message}");
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static string ResolveDatabasePath(string workingDirectory) =>
        ResolveRepository(workingDirectory).DatabasePath;

    private static RepositoryLocation ResolveRepository(string workingDirectory)
    {
        var currentRoot = ResolveCurrentRoot(workingDirectory);
        var worktrees = GetWorktrees(currentRoot);
        EnsureNoTrackedCylonPaths(worktrees);
        return new RepositoryLocation(
            worktrees[0],
            Path.GetFullPath(Path.Combine(worktrees[0], DatabaseRelativePath)));
    }

    private static string ResolveCurrentRoot(string workingDirectory)
    {
        var result = RunGit(workingDirectory, ["rev-parse", "--show-toplevel"], allowFailure: true);
        if (result.ExitCode != 0)
        {
            if (result.Error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                || result.Error.Contains("must be run in a work tree", StringComparison.OrdinalIgnoreCase))
                throw new InitializationException("The current directory is not inside a Git working tree.");

            throw GitFailure("rev-parse --show-toplevel", result.Error);
        }

        return result.Output.TrimEnd('\r', '\n');
    }

    private static IReadOnlyList<string> GetWorktrees(string currentRoot)
    {
        var result = RunGit(currentRoot, ["worktree", "list", "--porcelain", "-z"]);
        var worktrees = result.Output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(item => item.StartsWith("worktree ", StringComparison.Ordinal))
            .Select(item => Path.GetFullPath(item["worktree ".Length..]))
            .ToArray();
        if (worktrees.Length == 0)
            throw new InitializationException("Git did not report a main checkout for this repository.");

        return worktrees;
    }

    private static void EnsureNoTrackedCylonPaths(IReadOnlyList<string> worktrees)
    {
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var worktree in worktrees)
        {
            if (!Directory.Exists(worktree))
                continue;

            var result = RunGit(worktree, ["ls-files", "--", ".cylon"]);
            foreach (var trackedPath in result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (trackedPath == ".cylon" || trackedPath.StartsWith(".cylon/", StringComparison.Ordinal))
                    conflicts.Add(trackedPath);
            }
        }

        if (conflicts.Count > 0)
        {
            var paths = string.Join(", ", conflicts.Order(StringComparer.Ordinal));
            throw new InitializationException($"Tracked .cylon paths conflict with local Cylon data: {paths}");
        }
    }

    private static string GetGitPath(string repository, string gitPath)
    {
        var result = RunGit(repository, ["rev-parse", "--path-format=absolute", "--git-path", gitPath]);
        return result.Output.TrimEnd('\r', '\n');
    }

    private static void AddExcludeRule(string excludePath)
    {
        try
        {
            var contents = File.Exists(excludePath) ? File.ReadAllText(excludePath) : string.Empty;
            if (contents.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Any(line => string.Equals(line, ExcludeRule, StringComparison.Ordinal)))
                return;

            var prefix = contents.Length == 0 || contents.EndsWith('\n') ? string.Empty : Environment.NewLine;
            File.AppendAllText(excludePath, $"{prefix}{ExcludeRule}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InitializationException(
                $"Could not update the local Git exclude file '{excludePath}': {exception.Message}");
        }
    }

    private static void VerifyIgnoredPaths(string repository)
    {
        string[] paths =
        [
            ".cylon/work-items.sqlite",
            ".cylon/work-items.sqlite-wal",
            ".cylon/work-items.sqlite-shm",
            ".cylon/work-items.sqlite-journal"
        ];
        foreach (var path in paths)
        {
            var result = RunGit(repository, ["check-ignore", "--quiet", "--", path], allowFailure: true);
            if (result.ExitCode != 0)
            {
                if (result.ExitCode == 1)
                    throw new InitializationException($"Git does not ignore '{path}' after updating the local exclude file.");

                throw GitFailure($"check-ignore {path}", result.Error);
            }
        }
    }

    private static GitResult RunGit(string workingDirectory, string[] arguments, bool allowFailure = false)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InitializationException("Git did not start.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            throw new InitializationException($"Git could not run: {exception.Message}");
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            var result = new GitResult(
                process.ExitCode,
                outputTask.GetAwaiter().GetResult(),
                errorTask.GetAwaiter().GetResult());
            if (!allowFailure && result.ExitCode != 0)
                throw GitFailure(string.Join(' ', arguments), result.Error);
            return result;
        }
    }

    private static InitializationException GitFailure(string command, string error)
    {
        var detail = string.IsNullOrWhiteSpace(error) ? "Git returned an error." : error.Trim();
        return new InitializationException($"Git command '{command}' failed: {detail}");
    }

    private sealed record GitResult(int ExitCode, string Output, string Error);
    private sealed record RepositoryLocation(string MainRoot, string DatabasePath);
}

internal sealed class InitializationException(string message) : Exception(message);
