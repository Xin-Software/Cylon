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

public sealed class KnowledgeWorkspaceRegistry(string mainRoot)
{
    private readonly string _mainRoot = Path.GetFullPath(mainRoot);
    private string DirectoryPath => Path.Combine(_mainRoot, ".cylon", "workspaces");

    public KnowledgeWorkspace? Main => Find(_mainRoot);

    public KnowledgeWorkspace? Find(string root) => Resolve(IdFor(Path.GetFullPath(root)));

    public KnowledgeWorkspace Register(string root) =>
        RegisterIfOnBranch(root) ?? throw new WorkspaceBranchException("The knowledge workspace requires a named Git branch.");

    // Detached worktrees can still use the shared plans and work items.
    public KnowledgeWorkspace? RegisterIfOnBranch(string root)
    {
        root = Path.GetFullPath(root);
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

    public IEnumerable<Guid> RegisteredIds() =>
        Directory.Exists(DirectoryPath)
            ? Directory.EnumerateFiles(DirectoryPath, "*.json").Select(path => Guid.Parse(Path.GetFileNameWithoutExtension(path)))
            : [];

    private string? CurrentBranch(string root)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _mainRoot,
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
            throw new WorkspaceBranchException($"Git could not verify the workspace branch: {error.GetAwaiter().GetResult().Trim()}");
        foreach (var record in output.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0');
            if (!fields.Contains($"worktree {root}") || !Directory.Exists(root))
                continue;
            const string prefix = "branch refs/heads/";
            var branch = fields.FirstOrDefault(field => field.StartsWith(prefix, StringComparison.Ordinal));
            return branch?[prefix.Length..];
        }
        throw new WorkspaceBranchException("The knowledge workspace requires a registered Git worktree on a named branch.");
    }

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
