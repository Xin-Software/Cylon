using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static Cylon.Cli.SkillInstallFiles;

namespace Cylon.Cli;

internal static class SkillInstaller
{
    private const string ManifestPath = ".agents/cylon-install.json";
    private const string Prefix = ".agents/skills/";
    private const string RetiredKnowledgeReview = Prefix + "cylon/knowledge-review/SKILL.md";
    private static readonly string[] LegacyDefaultGroups = ["cylon"];
    private static readonly string[] LegacyAllGroups = ["cylon", "engineering", "productivity"];
    private static readonly string[] DefaultGroups = ["cylon", "knowledge"];
    private static readonly string[] AllGroups = ["cylon", "knowledge", "engineering", "productivity"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    private sealed record Manifest(int Version, string[] Groups, SortedDictionary<string, string> Baselines);

    internal static FileStream LockWorktree(string root)
    {
        var gitDir = RepositoryInitializer.RunGit(root, ["rev-parse", "--absolute-git-dir"]).Output.TrimEnd('\r', '\n');
        var timer = Stopwatch.StartNew();
        try
        {
            var path = CheckedPath(gitDir, "cylon-init.lock");
            while (true)
            {
                try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(30)) { Thread.Sleep(25); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InitializationException($"Could not lock setup for '{root}': {ex.Message}");
        }
    }

    internal static void Install(string root, string invocation, bool extras, TextWriter output)
    {
        using var resource = typeof(SkillInstaller).Assembly.GetManifestResourceStream("Cylon.LegacySkillHashes")!;
        var historical = JsonSerializer.Deserialize<Dictionary<string, string[]>>(resource)!;
        Install(root, invocation, extras, output, Path.Combine(AppContext.BaseDirectory, "skills"), historical);
    }

    internal static void Install(string root, string invocation, bool extras, TextWriter output, string package,
        IReadOnlyDictionary<string, string[]> historical)
    {
        try
        {
            var manifestBytes = Read(root, ManifestPath);
            var old = ReadManifest(manifestBytes);
            extras |= old?.Groups.Contains("engineering") == true;
            if (!extras && old == null)
                extras = HasLegacyExtras(root, package, historical);
            string[] groups = extras ? AllGroups : DefaultGroups;
            output.WriteLine($"Agent setup in '{root}'. Groups: {string.Join(", ", groups)}.");
            var nested = Path.Combine(invocation, ".agents", "skills");
            if (Path.GetFullPath(invocation) != root && Directory.Exists(nested))
                output.WriteLine($"Preserved nested skills at '{nested}'. Installation destination: '{root}'.");
            var plan = new Installation(root, old, historical);
            foreach (var group in groups)
                plan.AddGroup(package, group);
            plan.AddInstructions(extras);
            plan.AddCodingStandards();
            plan.AddGlossary();
            plan.RemoveRetiredAssets();
            plan.Apply(groups, manifestBytes, output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            throw new InitializationException($"Agent setup failed in '{root}': {ex.Message}");
        }
    }

    private sealed class Installation(string root, Manifest? old, IReadOnlyDictionary<string, string[]> historical)
    {
        private readonly SortedDictionary<string, string> baselines = new(StringComparer.Ordinal);
        private readonly List<Change> changes = [];
        private readonly List<string> preserved = [];

        internal void AddGroup(string package, string group)
        {
            var source = Path.Combine(package, group);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var key = Prefix + group + "/" + Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
                var target = File.ReadAllBytes(file);
                var current = Read(root, key);
                var baseline = old?.Baselines.GetValueOrDefault(key);
                var releaseHash = Hash(key, target);
                baselines.Add(key, releaseHash);
                if (current != null)
                {
                    var hash = Hash(key, current);
                    if (hash == releaseHash) continue;
                    if (hash != baseline && !(baseline == null && Known(historical, key, hash)))
                    {
                        if (baseline != releaseHash) throw Conflict(key);
                        preserved.Add(key);
                        continue;
                    }
                }
                changes.Add(new(key, current, PreserveEndings(key, current, target)));
            }
        }

        internal void AddInstructions(bool extras)
        {
            var agents = new SkillInstructions(root, "AGENTS.md", "CLAUDE.md");
            var claude = new SkillInstructions(root, "CLAUDE.md", "AGENTS.md");
            if (agents.IncludesPeer && (claude.Bytes == null || claude.IncludesPeer) || claude.IncludesPeer && agents.Bytes == null)
                throw new IOException("Missing or circular include between 'AGENTS.md' and 'CLAUDE.md'.");
            foreach (var doc in new[] { agents, claude })
            {
                var selected = !doc.IncludesPeer && (doc.Bytes != null || doc == agents && claude.Bytes == null);
                var template = SkillInstructions.Template(extras);
                if (selected) baselines.Add(doc.Name, Hash(doc.Name, Utf8.GetBytes(template)));
                if (doc.Section != null)
                {
                    var hash = Hash(doc.Name, Utf8.GetBytes(doc.Section));
                    var baseline = old?.Baselines.GetValueOrDefault(doc.Name);
                    if (selected && hash == baselines[doc.Name]) continue;
                    var recognized = baseline == null && SkillInstructions.IsKnownTemplate(doc.Section);
                    if (hash != baseline && !recognized)
                    {
                        if (!selected || baseline != baselines[doc.Name]) throw Conflict(doc.Name);
                        preserved.Add(doc.Name);
                        continue;
                    }
                }
                else if (!selected) continue;
                changes.Add(new(doc.Name, doc.Bytes, doc.Replace(selected ? template : null)));
            }
        }

        internal void AddCodingStandards()
        {
            const string path = "CODING_STANDARDS.md";
            if (Read(root, path) != null)
                return;

            const string template = """
                # Coding standards

                Record the conventions that apply to changes in this repository.

                ## Code conventions

                <!-- Document naming, formatting, and organization rules. Link to existing guidance where applicable. -->

                ## Verification

                <!-- List the build, test, lint, and formatting commands contributors should run. -->

                """;
            changes.Add(new(path, null, Utf8.GetBytes(template)));
        }

        internal void AddGlossary()
        {
            const string path = "GLOSSARY.md";
            if (Read(root, path) != null || Read(root, "GLOSSARY-MAP.md") != null)
                return;

            const string template = """
                # Project context

                Describe this context and why it exists.

                ## Language

                <!-- Replace these examples with terms and definitions from your project.

                **Workspace**:
                A shared area for a group's work.
                _Avoid_: Space, project area

                **Member**:
                A person who belongs to a workspace.
                _Avoid_: Participant, user

                -->

                """;
            changes.Add(new(path, null, Utf8.GetBytes(template)));
        }

        internal void RemoveRetiredAssets()
        {
            if (old != null)
            {
                foreach (var (key, baseline) in old.Baselines.Where(pair => pair.Key.StartsWith(Prefix) && !baselines.ContainsKey(pair.Key)))
                    RemoveRetiredAsset(key, baseline);
            }

            if (old?.Baselines.ContainsKey(RetiredKnowledgeReview) != true)
                RemoveRetiredAsset(RetiredKnowledgeReview, null);
        }

        private void RemoveRetiredAsset(string key, string? baseline)
        {
            var bytes = Read(root, key);
            if (bytes == null)
                return;

            var hash = Hash(key, bytes);
            if (hash != baseline && (baseline != null || !Known(historical, key, hash)))
                throw Conflict(key);

            changes.Add(new(key, bytes, null));
        }

        internal void Apply(string[] groups, byte[]? manifestBytes, TextWriter output)
        {
            var serialized = Utf8.GetBytes(JsonSerializer.Serialize(new Manifest(1, groups, baselines), Json) + "\n");
            if (!serialized.AsSpan().SequenceEqual(manifestBytes))
                changes.Add(new(ManifestPath, manifestBytes, serialized));
            foreach (var change in changes)
            {
                change.Apply(root);
                output.WriteLine($"{(change.Before == null ? "Installed" : change.After == null ? "Removed" : "Updated")} '{change.Path}'.");
            }
            foreach (var key in preserved) output.WriteLine($"Preserved locally edited '{key}'.");
            if (changes.Count == 0) output.WriteLine("No changes.");
            foreach (var group in groups) output.WriteLine($"Cylon skills are available at '{Path.Combine(root, ".agents", "skills", group)}'.");
        }
    }

    private static bool HasLegacyExtras(string root, string package, IReadOnlyDictionary<string, string[]> historical)
    {
        foreach (var group in LegacyAllGroups.Skip(1))
        {
            var source = Path.Combine(package, group);
            foreach (var file in Directory.EnumerateFiles(source, "SKILL.md", SearchOption.AllDirectories))
            {
                var key = Prefix + group + "/" + Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
                var bytes = Read(root, key);
                if (bytes == null) continue;
                var hash = Hash(key, bytes);
                if (hash == Hash(key, File.ReadAllBytes(file)) || Known(historical, key, hash))
                    return true;
            }
        }
        return false;
    }

    private static bool Known(IReadOnlyDictionary<string, string[]> historical, string key, string hash) =>
        historical.TryGetValue(key, out var hashes) && hashes.Contains(hash);

    private static IOException Conflict(string key) => new($"Conflict at '{key}'. Preserve local edits separately and reconcile before rerunning.");

    private static Manifest? ReadManifest(byte[]? bytes)
    {
        if (bytes == null) return null;
        var manifest = JsonSerializer.Deserialize<Manifest>(bytes, Json);
        if (manifest is not { Version: 1, Groups: not null, Baselines: not null }
            || !(manifest.Groups.SequenceEqual(AllGroups) || manifest.Groups.SequenceEqual(DefaultGroups)
                || manifest.Groups.SequenceEqual(LegacyAllGroups) || manifest.Groups.SequenceEqual(LegacyDefaultGroups)))
            throw new IOException($"Invalid format or groups in '{ManifestPath}'.");
        foreach (var (path, hash) in manifest.Baselines)
        {
            var parts = path.Split('/');
            if (path is not ("AGENTS.md" or "CLAUDE.md")
                && (!path.StartsWith(Prefix, StringComparison.Ordinal) || parts.Length < 4 || !manifest.Groups.Contains(parts[2])
                || parts.Skip(3).Any(part => !Regex.IsMatch(part, @"^[a-zA-Z0-9_-][a-zA-Z0-9_.-]*$") || part.EndsWith('.'))))
                throw new IOException($"Invalid managed path '{path}' in '{ManifestPath}'.");
            if (hash == null || !Regex.IsMatch(hash, "^[0-9a-f]{64}$"))
                throw new IOException($"Invalid baseline for '{path}' in '{ManifestPath}'.");
        }
        return manifest;
    }
}
