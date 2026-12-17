using System.Text;
using System.Text.Json.Nodes;
using Cylon.Cli;

namespace Cylon.Tests.Cli;

public sealed class SkillInstallerTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("cylon-skill-tests-").FullName;
    private string Root => Path.Combine(directory, "repository");
    private string Package => Path.Combine(directory, "package");
    private const string Asset = ".agents/skills/cylon/alpha/SKILL.md";
    private const string Manifest = ".agents/cylon-install.json";
    private readonly Dictionary<string, string[]> history = [];

    public SkillInstallerTests()
    {
        Directory.CreateDirectory(Root);
        foreach (var group in new[] { "cylon", "knowledge", "engineering", "productivity" })
            Put(Package, $"{group}/alpha/SKILL.md", "one\n");
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static string Put(string root, string key, string value)
    {
        var path = Path.Combine(root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
        return path;
    }

    private string Init(bool extras = false, TextWriter? writer = null)
    {
        writer ??= new StringWriter();
        SkillInstaller.Install(Root, Root, extras, writer, Package, history);
        return writer.ToString()!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpgradeLegacyManifestAndMoveReviewSkill(bool extras)
    {
        const string retired = ".agents/skills/cylon/knowledge-review/SKILL.md";
        var groups = extras ? new[] { "cylon", "engineering", "productivity" } : ["cylon"];
        var legacyReview = SkillInstallFiles.Utf8.GetBytes("old review");
        var manifest = new JsonObject
        {
            ["version"] = 1,
            ["groups"] = new JsonArray(groups.Select(group => (JsonNode?)JsonValue.Create(group)).ToArray()),
            ["baselines"] = new JsonObject { [retired] = SkillInstallFiles.Hash(retired, legacyReview) }
        };
        var path = Put(Root, retired, "locally edited review");
        var snapshot = manifest.ToJsonString();
        Put(Root, Manifest, snapshot);
        Put(Package, "knowledge/knowledge-review/SKILL.md", "new review");

        var error = Assert.Throws<InitializationException>(() => Init());
        Assert.Contains(retired, error.Message);
        Assert.Equal("locally edited review", File.ReadAllText(path));
        Assert.Equal(snapshot, File.ReadAllText(Path.Combine(Root, Manifest)));
        Assert.False(Directory.Exists(Path.Combine(Root, ".agents/skills/knowledge")));

        File.WriteAllBytes(path, legacyReview);
        Init();

        Assert.False(File.Exists(path));
        Assert.Equal("new review", File.ReadAllText(Path.Combine(Root, ".agents/skills/knowledge/knowledge-review/SKILL.md")));
        Assert.Equal(extras, Directory.Exists(Path.Combine(Root, ".agents/skills/engineering")));
        var updated = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, Manifest)))!;
        Assert.Equal(extras ? new[] { "cylon", "knowledge", "engineering", "productivity" } : ["cylon", "knowledge"],
            updated["groups"]!.AsArray().Select(group => group!.GetValue<string>()));
        Assert.Contains("No changes", Init());
    }

    [Fact]
    public void AdoptLegacyReviewSkillWithoutManifest()
    {
        const string retired = ".agents/skills/cylon/knowledge-review/SKILL.md";
        var bytes = SkillInstallFiles.Utf8.GetBytes("old review");
        history.Add(retired, [SkillInstallFiles.Hash(retired, bytes)]);
        var path = Put(Root, retired, "old review");
        Put(Package, "knowledge/knowledge-review/SKILL.md", "new review");

        Init();

        Assert.False(File.Exists(path));
        Assert.Equal("new review", File.ReadAllText(Path.Combine(Root, ".agents/skills/knowledge/knowledge-review/SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(Root, ".agents/skills/engineering")));
    }

    [Theory]
    [InlineData(null, null, true, false)]
    [InlineData("Local\n", null, true, false)]
    [InlineData(null, "Local\n", false, true)]
    [InlineData("A", "C", true, true)]
    [InlineData("<!--\n@CLAUDE.md\nUse Jira as the issue tracker.\n-->", null, true, false)]
    [InlineData("@./CLAUDE.md\n", "C", false, true)]
    [InlineData("A", "@/AGENTS.md\n", true, false)]
    public void ChooseInstructionFiles(string? agents, string? claude, bool ownsAgents, bool ownsClaude)
    {
        if (agents != null) Put(Root, "AGENTS.md", agents);
        if (claude != null) Put(Root, "CLAUDE.md", claude);
        Init();
        Check("AGENTS.md", agents, ownsAgents);
        Check("CLAUDE.md", claude, ownsClaude);
        var timestamps = Directory.GetFiles(Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.GetLastWriteTimeUtc);
        Assert.Contains("No changes", Init());
        Assert.All(timestamps, entry => Assert.Equal(entry.Value, File.GetLastWriteTimeUtc(entry.Key)));

        void Check(string name, string? initial, bool owns)
        {
            var path = Path.Combine(Root, name);
            Assert.Equal(initial != null || owns, File.Exists(path));
            if (!File.Exists(path)) return;
            var text = File.ReadAllText(path);
            Assert.StartsWith(initial ?? "", text);
            Assert.Equal(owns, text.Contains("<!-- cylon:begin -->"));
        }
    }

    [Theory]
    [InlineData("@CLAUDE.md", null)]
    [InlineData("@CLAUDE.md", "@AGENTS.md")]
    [InlineData("<!-- cylon:begin -->", null)]
    [InlineData("<!-- cylon:end -->", null)]
    [InlineData("<!-- cylon:begin -->\n<!-- cylon:end -->\n<!-- cylon:begin -->", null)]
    [InlineData("## Agent skills\r\n### Issue tracker\r\nSee `docs/agents/issue-tracker.md`.", null)]
    [InlineData(null, "- Use Jira as the issue tracker.")]
    [InlineData("<!-- cylon:begin -->\nunknown\n<!-- cylon:end -->", null)]
    public void ReportInstructionConflictsBeforeWrites(string? agents, string? claude)
    {
        if (agents != null) Put(Root, "AGENTS.md", agents);
        if (claude != null) Put(Root, "CLAUDE.md", claude);
        Assert.Throws<InitializationException>(() => Init());
        Assert.False(Directory.Exists(Path.Combine(Root, ".agents")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstallsAndUpgradesKnowledgeGuidance(bool extras)
    {
        Put(Root, "AGENTS.md", "Local guidance\n");
        Init(extras);
        var path = Path.Combine(Root, "AGENTS.md");
        var installed = File.ReadAllText(path);
        Assert.Contains("before planning, diagnosis, code changes, and review", installed);
        Assert.Contains("Simple file lookups do not require a search", installed);
        Assert.Contains("current code as authoritative", installed);
        Assert.Contains("Verify committed knowledge-events/ changes", installed);
        Assert.StartsWith("Local guidance\n", installed);

        var previous = installed.Replace(
            "Use [retrieve-knowledge](.agents/skills/knowledge/retrieve-knowledge/SKILL.md) before planning, diagnosis, code changes, and review.\n" +
            "Simple file lookups do not require a search.\n" +
            "Treat current code as authoritative and check stored claims against their sources.\n" +
            "Never change code solely to match stored knowledge.\n" +
            "Use [write-knowledge](.agents/skills/knowledge/write-knowledge/SKILL.md) to correct affected concepts and record verified durable context.\n" +
            "Verify committed knowledge-events/ changes against the corresponding source changes after commit.",
            "Use [retrieve-knowledge](.agents/skills/knowledge/retrieve-knowledge/SKILL.md) when work depends on stored project knowledge.\n" +
            "Use [write-knowledge](.agents/skills/knowledge/write-knowledge/SKILL.md) when a verified rule or source location changes.");
        Assert.NotEqual(installed, previous);
        File.WriteAllText(path, previous);
        File.Delete(Path.Combine(Root, Manifest));
        Init(extras);
        Assert.Equal(installed, File.ReadAllText(path));
    }

    [Fact]
    public void UpgradesKeepInstructionBytesOutsideMarkers()
    {
        var prefix = "\uFEFFBuild\r\n\r\n";
        var path = Put(Root, "AGENTS.md", prefix);
        Init();
        File.AppendAllText(path, "Keep this\n");
        Init(true);
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.StartsWith(prefix, text);
        Assert.EndsWith("\r\nKeep this\n", text);
        Assert.Contains("engineering/to-plan", text);
        File.WriteAllText(path, text.Replace("## Cylon records", "## Local Cylon records"));
        Assert.Contains("Preserved locally edited", Init());
        Assert.Contains("## Local Cylon records", File.ReadAllText(path));
    }

    [Fact]
    public void AdoptsHistoricalFilesAndExtrasWithNormalizedLineEndings()
    {
        const string optional = ".agents/skills/engineering/alpha/SKILL.md";
        history[optional] = [SkillInstallFiles.Hash(optional, "legacy\n"u8.ToArray())];
        var path = Put(Root, optional, "legacy\r\n");
        Assert.Contains("engineering", Init());
        Assert.Equal("one\r\n", File.ReadAllText(path));
        Assert.True(File.Exists(Path.Combine(Root, ".agents/skills/productivity/alpha/SKILL.md")));
        Assert.Contains("No changes", Init());
    }

    [Fact]
    public void InvalidUtf8LocalEditRetainsItsBytes()
    {
        Init();
        byte[] edit = [0xff, 0x80];
        File.WriteAllBytes(Path.Combine(Root, Asset), edit);
        Assert.Contains("Preserved locally edited", Init());
        Assert.Equal(edit, File.ReadAllBytes(Path.Combine(Root, Asset)));
    }

    [Fact]
    public void UnrecognizedHistoricalFileRequiresResolution()
    {
        var path = Put(Root, Asset, "unknown");
        Assert.Contains(Asset, Assert.Throws<InitializationException>(() => Init()).Message);
        Assert.Equal("unknown", File.ReadAllText(path));
        Assert.False(File.Exists(Path.Combine(Root, Manifest)));
    }

    [Fact]
    public void ConflictingUpgradeAndRetirementPreserveLocalEdits()
    {
        Put(Package, "cylon/beta.md", "base");
        Init();
        Put(Root, Asset, "edited");
        Put(Package, "cylon/alpha/SKILL.md", "new");
        Assert.Contains(Asset, Assert.Throws<InitializationException>(() => Init()).Message);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(Root, Asset)));
        File.Delete(Path.Combine(Root, Asset));
        Init();
        Assert.Equal("new", File.ReadAllText(Path.Combine(Root, Asset)));

        const string retired = ".agents/skills/cylon/beta.md";
        File.Delete(Path.Combine(Package, "cylon/beta.md"));
        Put(Root, retired, "edited");
        Assert.Contains(retired, Assert.Throws<InitializationException>(() => Init()).Message);
        Put(Root, retired, "base");
        Assert.Contains("Removed", Init());
        Assert.False(File.Exists(Path.Combine(Root, retired)));
    }

    [Fact]
    public void InterruptedUpgradeConvergesAndPreservesLaterEdits()
    {
        Put(Package, "cylon/z.md", "old");
        Init();
        var manifest = File.ReadAllBytes(Path.Combine(Root, Manifest));
        Put(Package, "cylon/alpha/SKILL.md", "two");
        Put(Package, "cylon/z.md", "two");
        Assert.Throws<InitializationException>(() => Init(writer: new InterruptAfterUpdate()));
        Assert.Equal(manifest, File.ReadAllBytes(Path.Combine(Root, Manifest)));
        Assert.Equal("two", File.ReadAllText(Path.Combine(Root, Asset)));
        Put(Root, Asset, "intervening edit");
        Assert.Throws<InitializationException>(() => Init());
        Assert.Equal("intervening edit", File.ReadAllText(Path.Combine(Root, Asset)));
        Put(Root, Asset, "two");
        Init();
        Assert.Equal("two", File.ReadAllText(Path.Combine(Root, ".agents/skills/cylon/z.md")));
        Assert.Contains("No changes", Init());
    }

    private sealed class InterruptAfterUpdate : StringWriter
    {
        public override void WriteLine(string? value)
        {
            if (value?.StartsWith("Updated ") == true) throw new IOException("Simulated interruption");
        }
    }

    [Theory]
    [InlineData(Asset, true)]
    [InlineData(Manifest, true)]
    [InlineData("AGENTS.md", false)]
    public void RefusesLinksIncludingBrokenTargets(string key, bool existingTarget)
    {
        if (OperatingSystem.IsWindows()) return;
        var external = Path.Combine(directory, "sentinel");
        if (existingTarget) File.WriteAllText(external, "keep");
        var link = Path.Combine(Root, key);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        File.CreateSymbolicLink(link, external);
        Assert.Contains("is a link", Assert.Throws<InitializationException>(() => Init()).Message);
        Assert.Equal(existingTarget, File.Exists(external));
        if (existingTarget) Assert.Equal("keep", File.ReadAllText(external));
    }

    [Fact]
    public void MalformedManifestCannotRetireUnmanagedPaths()
    {
        Init();
        var path = Path.Combine(Root, Manifest);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        manifest["baselines"]![".agents/skills/cylon/../../../outside"] = new string('0', 64);
        File.WriteAllText(path, manifest.ToJsonString());
        Assert.Contains("Invalid managed path", Assert.Throws<InitializationException>(() => Init()).Message);
    }
}
