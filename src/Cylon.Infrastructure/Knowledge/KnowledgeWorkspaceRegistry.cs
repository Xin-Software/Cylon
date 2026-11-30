using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cylon.Infrastructure.Knowledge;

public sealed record KnowledgeWorkspace(Guid Id, string Root, string Branch)
{
    [JsonIgnore]
    public string DatabasePath => Path.Combine(Root, ".cylon", "knowledge.sqlite");
}

public sealed class WorkspaceBranchException(string message) : InvalidOperationException(message);

public sealed class KnowledgeWorkspaceRegistry(string? mainRoot)
{
    private readonly string? _mainRoot = mainRoot == null ? null : NormalizeRoot(mainRoot);
    private string DirectoryPath => Path.Combine(_mainRoot
        ?? throw new WorkspaceBranchException("No Git worktree is available for knowledge."), ".cylon", "workspaces");

    public static KnowledgeWorkspaceRegistry Discover(string workingDirectory)
    {
        var main = ReadWorktrees(workingDirectory, allowMissingRepository: true).FirstOrDefault();
        var registry = new KnowledgeWorkspaceRegistry(main?.Root);
        if (main?.Branch != null && !File.Exists(registry.RecordPath(IdFor(main.Root))))
            registry.Register(main.Root);
        return registry;
    }

    public KnowledgeWorkspace? Main => _mainRoot == null ? null : Find(_mainRoot);

    public KnowledgeWorkspace? Find(string root) => Resolve(IdFor(NormalizeRoot(root)));

    public KnowledgeWorkspace Register(string root) =>
        RegisterIfOnBranch(root) ?? throw new WorkspaceBranchException("The knowledge workspace requires a named Git branch.");

    // Detached worktrees can still use the shared plans and work items.
    public KnowledgeWorkspace? RegisterIfOnBranch(string root)
    {
        root = NormalizeRoot(root);
        var id = IdFor(root);
        if (Resolve(id) is { } registered)
            return registered;

        var branch = CurrentBranch(root);
        if (branch is null)
            return null;
        var workspace = new KnowledgeWorkspace(id, root, branch);
        Directory.CreateDirectory(DirectoryPath);
        var path = RecordPath(id);
        var temporary = Path.Combine(DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(workspace));
            try
            {
                File.Move(temporary, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // A concurrent initializer published the registration first.
            }
            return Resolve(id) ?? throw new IOException("The workspace registration disappeared.");
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public KnowledgeWorkspace? Resolve(Guid id)
    {
        if (_mainRoot == null)
            return null;
        var path = RecordPath(id);
        if (!File.Exists(path))
            return null;
        var workspace = JsonSerializer.Deserialize<KnowledgeWorkspace>(File.ReadAllText(path));
        if (workspace is null || workspace.Id != id || IdFor(workspace.Root) != id)
            throw new InvalidDataException("The knowledge workspace registration is invalid.");
        if (CurrentBranch(workspace.Root) != workspace.Branch)
            throw new WorkspaceBranchException($"The knowledge workspace requires branch '{workspace.Branch}'.");
        return workspace;
    }

    public IEnumerable<Guid> RegisteredIds()
    {
        if (_mainRoot == null || !Directory.Exists(DirectoryPath)) yield break;
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                yield return id;
    }

    private string? CurrentBranch(string root)
    {
        if (_mainRoot != null && Directory.Exists(root))
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var worktree = ReadWorktrees(_mainRoot).FirstOrDefault(entry => string.Equals(entry.Root, root, comparison));
            if (worktree != null)
                return worktree.Branch;
        }
        throw new WorkspaceBranchException("The knowledge workspace requires a registered Git worktree on a named branch.");
    }

    private sealed record GitWorktree(string Root, string? Branch);

    private static IReadOnlyList<GitWorktree> ReadWorktrees(string directory, bool allowMissingRepository = false)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "worktree", "list", "--porcelain", "-z" }
        };
        using var process = Process.Start(start) ?? throw new IOException("Git did not start.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            if (allowMissingRepository)
                return [];
            throw new WorkspaceBranchException($"Git could not verify the workspace branch: {error.GetAwaiter().GetResult().Trim()}");
        }
        var worktrees = new List<GitWorktree>();
        foreach (var record in output.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0');
            const string rootPrefix = "worktree ";
            const string branchPrefix = "branch refs/heads/";
            var root = fields.First(field => field.StartsWith(rootPrefix, StringComparison.Ordinal))[rootPrefix.Length..];
            var branch = fields.FirstOrDefault(field => field.StartsWith(branchPrefix, StringComparison.Ordinal));
            worktrees.Add(new GitWorktree(NormalizeRoot(root), branch?[branchPrefix.Length..]));
        }
        return worktrees;
    }

    private static string NormalizeRoot(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private string RecordPath(Guid id) => Path.Combine(DirectoryPath, $"{id:N}.json");

    private static Guid IdFor(string root)
    {
        var path = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(path)).AsSpan(0, 16));
    }
}

public sealed class KnowledgeWorkspaceSelection
{
    public KnowledgeWorkspace? Workspace { get; set; }
}
