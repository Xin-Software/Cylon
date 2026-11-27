using System.Diagnostics;
using System.Text;

namespace Cylon.Infrastructure.Knowledge;

public sealed record KnowledgeRepositorySource(string Path, string State, string Content);

public static class KnowledgeGitEvents
{
    public const string DirectoryName = "knowledge-events";

    public static string ReadHead(string root) => Encoding.ASCII.GetString(
        Git(root, ["rev-parse", "--verify", "--quiet", "HEAD"], allowUnborn: true)).Trim();

    public static IReadOnlyList<KnowledgeEventFile> ReadCommitted(string root) => ReadCommitted(root, out _);

    public static IReadOnlyList<KnowledgeEventFile> ReadCommitted(string root, out string commit)
    {
        // Pin the tree before reading blobs. A concurrent commit must not mix two trees.
        commit = ReadHead(root);
        if (commit.Length == 0) return [];
        var changed = Git(root, ["log", "--format=", "--full-history", "-m", "--no-renames", "--diff-filter=MDT",
            "--name-only", commit, "--", DirectoryName]);
        if (changed.Length > 0)
            throw new InvalidDataException("Committed knowledge event files cannot be changed or removed.");
        return ReadTree(root, commit);
    }

    public static void StageAndVerify(string root, IReadOnlyList<string> pending, Action verifyCheckout)
    {
        // Lock the real index while a temporary index receives and verifies the export.
        var configuredIndex = Environment.GetEnvironmentVariable("GIT_INDEX_FILE");
        var index = configuredIndex == null
            ? Encoding.UTF8.GetString(Git(root, ["rev-parse", "--git-path", "index"])).TrimEnd('\r', '\n')
            : configuredIndex;
        index = Path.GetFullPath(index, root);
        var lockPath = index + ".lock";
        var temporary = index + ".cylon-" + Guid.NewGuid().ToString("N");
        using var indexLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var ownsLock = true;
        try
        {
            verifyCheckout();
            if (File.Exists(index)) File.Copy(index, temporary);
            foreach (var batch in pending.Chunk(64))
            {
                Git(root, ["add", "--", ..batch.Select(id => DirectoryName + "/" + id)], indexFile: temporary);
                verifyCheckout();
            }
            var tree = Encoding.ASCII.GetString(Git(root, ["write-tree"], indexFile: temporary)).Trim();
            var staged = ReadTree(root, tree);
            var ids = staged.Select(file => file.Id).ToHashSet(StringComparer.Ordinal);
            if (ReadCommitted(root).Any(file => !ids.Contains(file.Id)) || pending.Any(id => !ids.Contains(id)))
                throw new InvalidDataException("The index must retain all committed and exported knowledge events.");
            KnowledgeEventReplay.Replay(staged);
            verifyCheckout();
            using (var source = File.OpenRead(temporary)) source.CopyTo(indexLock);
            indexLock.Flush(flushToDisk: true);
            verifyCheckout();
            indexLock.Dispose();
            File.Move(lockPath, index, overwrite: true);
            ownsLock = false;
            // Git does not lock HEAD with the index. Detect changes after publication too.
            verifyCheckout();
        }
        finally
        {
            File.Delete(temporary);
            File.Delete(temporary + ".lock");
            indexLock.Dispose();
            if (ownsLock) File.Delete(lockPath);
        }
    }

    private static List<KnowledgeEventFile> ReadTree(string root, string treeId)
    {
        var tree = Encoding.UTF8.GetString(Git(root, ["ls-tree", "-r", "-z", treeId, "--", DirectoryName]));
        var files = new List<KnowledgeEventFile>();
        foreach (var entry in tree.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry.Split('\t', 2);
            var blob = fields[0].Split(' ');
            var path = fields[1];
            var prefix = DirectoryName + "/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || blob[0] != "100644" || blob[1] != "blob")
                throw new InvalidDataException($"Invalid knowledge event entry: {path}.");
            string id = path[prefix.Length..];
            if (id.Length != 64 || id.Any(c => !(c is >= 'a' and <= 'f' or >= '0' and <= '9')))
                throw new InvalidDataException($"Invalid knowledge event filename: {path}.");
            files.Add(new(id, Git(root, ["cat-file", "blob", blob[2]])));
        }
        return files;
    }

    public static IReadOnlyList<KnowledgeRepositorySource> ReadSources(string root, string commit, IEnumerable<string> paths)
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        var blobs = SourceBlobs(root, commit, selected);
        return selected.Order(StringComparer.Ordinal).Select(path => ReadSource(root, path, blobs.GetValueOrDefault(path))).ToArray();
    }

    private static Dictionary<string, string> SourceBlobs(string root, string commit, HashSet<string> paths)
    {
        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count == 0 || commit.Length == 0) return blobs;
        var tree = Git(root, ["ls-tree", "-r", "-z", commit]);
        foreach (var entry in Encoding.UTF8.GetString(tree).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry.Split('\t', 2);
            var metadata = fields[0].Split(' ');
            // Regular committed blobs never follow working-tree or committed symlinks.
            if (paths.Contains(fields[1]) && metadata[0] is "100644" or "100755" && metadata[1] == "blob")
                blobs.Add(fields[1], metadata[2]);
        }
        return blobs;
    }

    private static KnowledgeRepositorySource ReadSource(string root, string path, string? blob)
    {
        if (blob == null) return new(path, "missing", "");
        var bytes = Git(root, ["cat-file", "blob", blob]);
        if (bytes.AsSpan().Contains((byte)0)) return new(path, "unavailable", "");
        try { return new(path, "current", new UTF8Encoding(false, true).GetString(bytes)); }
        catch (DecoderFallbackException) { return new(path, "unavailable", ""); }
    }

    private static byte[] Git(string root, string[] arguments, bool allowUnborn = false, string? indexFile = null)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        if (indexFile != null) start.Environment["GIT_INDEX_FILE"] = indexFile;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Git did not start.");
        var error = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        if (process.ExitCode != 0 && !(allowUnborn && process.ExitCode == 1))
            throw new IOException($"Git {arguments[0]} failed: {error.GetAwaiter().GetResult().Trim()}");
        return output.ToArray();
    }
}
