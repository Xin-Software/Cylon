using System.Diagnostics;
using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;
using static Cylon.Cli.RepositoryInitializer;

namespace Cylon.Cli;

internal static class KnowledgeHooks
{
    private static readonly string[] Events = ["pre-commit", "post-commit", "post-merge"];

    public static void Install(string workingDirectory)
    {
        try
        {
            var root = ResolveCurrentRoot(workingDirectory);
            var common = RunGit(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"]).Output.TrimEnd('\r', '\n');
            var privateDirectory = Path.Combine(common, "cylon-knowledge-hooks");
            if (new DirectoryInfo(privateDirectory).LinkTarget != null)
                throw new IOException("The hook installation directory cannot be a symbolic link.");
            Directory.CreateDirectory(privateDirectory);
            using var installLock = LockInstaller(privateDirectory);
            using var resource = typeof(KnowledgeHooks).Assembly.GetManifestResourceStream("Cylon.KnowledgeHook")!;
            using var reader = new StreamReader(resource);
            var script = reader.ReadToEnd().ReplaceLineEndings("\n");
            var previousScriptPath = Path.Combine(privateDirectory, "installed-template");
            var previous = File.Exists(previousScriptPath) ? File.ReadAllText(previousScriptPath) : null;
            Configure(root, "cylon.knowledgeHookCli", typeof(KnowledgeHooks).Assembly.Location);
            var customPath = RunGit(root, ["config", "--get", "core.hooksPath"], allowFailure: true).ExitCode == 0;
            foreach (var name in Events)
            {
                var defaultPath = Path.Combine(common, "hooks", name);
                if (!customPath && InstallScript(defaultPath, script, previous))
                    continue;

                // Configured Git hooks run alongside existing hooks and keep their files intact.
                var path = Path.Combine(privateDirectory, name);
                if (!InstallScript(path, script, previous))
                    throw new IOException($"The Cylon hook installation path already contains a different file: {path}");
                var available = RunGit(root, ["hook", "list", name], allowFailure: true);
                if (available.ExitCode is not (0 or 1))
                    throw new IOException("Installing alongside existing hooks requires Git with configured hook support.");
                var key = $"hook.cylon-knowledge-{name}";
                if (OperatingSystem.IsWindows()) path = path.Replace('\\', '/');
                Configure(root, key + ".command", "sh '" + path.Replace("'", "'\\''") + "'");
                Configure(root, key + ".event", name);
            }
            if (previous != script)
                File.WriteAllText(previousScriptPath, script);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InitializationException($"Could not install knowledge hooks: {ex.Message}");
        }
    }

    private static FileStream LockInstaller(string directory)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try { return File.Open(Path.Combine(directory, "install.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(10)) { Thread.Sleep(25); }
        }
    }

    private static bool InstallScript(string path, string script, string? previous)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null || file.Directory!.LinkTarget != null)
            return false;
        var current = file.Exists ? File.ReadAllText(path) : null;
        if (current != null && current != script && current != previous)
            return false;
        if (current != script)
        {
            file.Directory.Create();
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, script);
                SetExecutable(temporary);
                File.Move(temporary, path, overwrite: current != null);
            }
            finally { File.Delete(temporary); }
        }
        else
            SetExecutable(path);
        return true;
    }

    private static void SetExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
    }

    private static void Configure(string root, string key, string value)
    {
        var current = RunGit(root, ["config", "--local", "--get", key], allowFailure: true);
        if (current.ExitCode != 0 || current.Output.TrimEnd('\r', '\n') != value)
            RunGit(root, ["config", "--local", key, value]);
    }

    public static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        try
        {
            var root = ResolveCurrentRoot(directory);
            var registry = KnowledgeWorkspaceRegistry.Discover(root);
            var workspace = registry.Find(root);
            if (args[1] == "resolve")
            {
                if (workspace == null) throw new InvalidOperationException("Initialize this knowledge workspace first.");
                KnowledgeWorkspaceOutbox.ChooseResolution(registry, workspace.Id, args[2..]);
                output.WriteLine("Knowledge resolution queued for commit.");
            }
            else if (args[2] == "pre-commit")
            {
                var pending = workspace == null ? [] : KnowledgeWorkspaceOutbox.Export(registry, workspace.Id);
                KnowledgeGitEvents.StageAndVerify(root, pending);
            }
            else if (workspace != null && args[2] == "post-commit")
                KnowledgeWorkspaceOutbox.Acknowledge(registry, workspace.Id);
            else if (workspace != null)
            {
                var result = KnowledgeWorkspaceBootstrap.Initialize(registry, workspace.Id);
                foreach (var document in result.Conflicts)
                {
                    var leaves = KnowledgeWorkspaceOutbox.Leaves(workspace, document);
                    error.WriteLine($"Unresolved knowledge fork for {document}. Leaves: {string.Join(" ", leaves)}");
                }
                if (result.Conflicts.Count > 0)
                {
                    error.WriteLine("Use 'cylon knowledge resolve <chosen-leaf> <other-leaf>...' to select a version.");
                    return 1;
                }
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or InitializationException or SqliteException or ArgumentException or OverflowException)
        {
            error.WriteLine($"Knowledge {args[1]} failed: {ex.Message}");
            return 1;
        }
    }
}
