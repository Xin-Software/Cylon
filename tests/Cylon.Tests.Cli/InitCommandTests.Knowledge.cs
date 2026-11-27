using System.Security.Cryptography;
using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;

namespace Cylon.Tests.Cli;

public sealed partial class InitCommandTests
{
    private static (int ExitCode, string Error) RunLegacyInit(string root)
    {
        try { Cylon.Cli.RepositoryInitializer.Initialize(root); return (0, ""); }
        catch (Cylon.Cli.InitializationException exception) { return (1, exception.Message); }
    }

    private const string EventTime = "2026-11-21T01:00:00.0000000+00:00";

    [Fact]
    public void CleanCloneReplaysOnlyCommittedEventsAndKeepsKnowledgeLocal()
    {
        var folder = CreateTestDirectory();
        var main = Path.Combine(folder, "main");
        var clone = Path.Combine(folder, "clone");
        try
        {
            CreateRepository(main);
            var doc = Seed();
            var file = CommitEvent(main, doc);
            RunGit(folder, "clone", "--quiet", main, clone);
            var invalid = Path.Combine(clone, KnowledgeGitEvents.DirectoryName, file.Id);
            File.WriteAllText(invalid, "uncommitted changes");
            File.WriteAllText(Path.Combine(clone, KnowledgeGitEvents.DirectoryName, "invalid"), "");
            Assert.Equal(0, RunLegacyInit(clone).ExitCode);
            var workspace = new KnowledgeWorkspaceRegistry(clone).Main!;
            Assert.Equal(doc.Title, Scalar(workspace, "SELECT title FROM knowledge_documents WHERE owner='concept'"));
            Assert.Equal(file.Id, Scalar(workspace, "SELECT event_id FROM knowledge_event_heads"));
            Assert.Equal("src/Example.cs", Scalar(workspace, "SELECT resource FROM knowledge_document_sources"));
            Assert.Equal("guide", Scalar(workspace, "SELECT tag FROM knowledge_revision_tags"));
            Assert.Equal(doc.Markdown, Scalar(workspace, "SELECT content FROM knowledge_documents_fts WHERE reference='concept:seed'"));
            Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_indexing_jobs"));
            Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM sqlite_master WHERE name = 'plans'"));
            AssertIgnored(clone, ".cylon/knowledge.sqlite");
            Assert.Equal(0, RunLegacyInit(clone).ExitCode);
            Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_changes WHERE reference='concept:seed'"));
            RunGit(clone, "checkout", "--quiet", "-b", "wrong-branch");
            Assert.NotEqual(0, RunLegacyInit(clone).ExitCode);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void RemovedCommittedEventStopsInitializationAndPreservesProjection()
    {
        var folder = CreateTestDirectory();
        try
        {
            CreateRepository(folder);
            var file = CommitEvent(folder, Seed());
            Assert.Equal(0, RunLegacyInit(folder).ExitCode);
            RunGit(folder, "rm", "--", KnowledgeGitEvents.DirectoryName + "/" + file.Id);
            RunGit(folder, "commit", "--quiet", "--no-verify", "-m", "Remove committed event");
            var result = RunLegacyInit(folder);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("cannot be changed or removed", result.Error);
            var workspace = new KnowledgeWorkspaceRegistry(folder).Main!;
            Assert.Equal(file.Id, Scalar(workspace, "SELECT event_id FROM knowledge_event_heads"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("ancestor", true)]
    [InlineData("pending", false)]
    [InlineData("divergent", false)]
    public void LinkedBootstrapUsesOnlyEligibleSnapshots(string scenario, bool eligible)
    {
        var folder = CreateTestDirectory();
        var main = Path.Combine(folder, "main");
        var linked = Path.Combine(folder, "linked");
        try
        {
            CreateRepository(main);
            var doc = Seed();
            var seed = CommitEvent(main, doc);
            RunGit(main, "worktree", "add", "--quiet", "-b", "linked", linked);
            if (scenario == "divergent") CommitEvent(main, doc with { Revision = 2 }, seed.Id);
            var result = RunLegacyInit(main);
            Assert.True(result.ExitCode == 0, result.Error);
            var registry = new KnowledgeWorkspaceRegistry(main);
            var source = registry.Main!;
            Scalar(source, $"""
                INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
                VALUES('reviewed','concept:seed',1,'review','{EventTime}');
                INSERT INTO knowledge_reviews VALUES(last_insert_rowid(),'private','{doc.Id}',1,'{EventTime}','accurate','private','[]','agent',null);
                """);
            if (scenario == "pending")
                Scalar(source, "INSERT INTO knowledge_outbox VALUES('pending',X'00')");
            var latest = CommitEvent(linked, doc with { Title = "Linked", Revision = 2 }, seed.Id);
            var workspace = registry.Register(linked);
            var bootstrap = KnowledgeWorkspaceBootstrap.Initialize(registry, workspace.Id);
            Assert.Equal(eligible, bootstrap.UsedSnapshot);
            Assert.Empty(bootstrap.Conflicts);
            Assert.Equal("Linked", Scalar(workspace, "SELECT title FROM knowledge_documents WHERE owner='concept'"));
            Assert.Equal(latest.Id, Scalar(workspace, "SELECT event_id FROM knowledge_event_heads"));
            Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM knowledge_reviews"));
            Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM knowledge_changes WHERE change_kind = 'review'"));
            Assert.Equal(1L, Scalar(source, "SELECT count(*) FROM knowledge_reviews"));
            Assert.Equal(2L, Scalar(workspace, "SELECT count(*) FROM knowledge_applied_events"));
            Assert.Equal(2L, Scalar(workspace, "SELECT count(*) FROM knowledge_revisions WHERE reference='concept:seed'"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ForkAndResolutionConvergeAcrossIncrementalFreshAndSnapshotReplay()
    {
        var folder = CreateTestDirectory();
        var main = Path.Combine(folder, "main");
        var fresh = Path.Combine(folder, "fresh");
        var linked = Path.Combine(folder, "linked");
        try
        {
            CreateRepository(main);
            var doc = Seed();
            var seed = CommitEvent(main, doc);
            var leftState = doc with
            {
                Revision = 2, Title = "Left", Tags = ["left"],
                Relationships = [new(new(Guid.NewGuid(), doc.Reference, "concept:target", "supports", "explicit",
                    doc.Reference, 2, null, "branch", null, null, false), EventTime)]
            };
            var left = CommitEvent(main, leftState, seed.Id);
            var laterLeft = CommitEvent(main, leftState with { Revision = 3, Title = "Later" }, left.Id);
            Assert.Equal(0, RunLegacyInit(main).ExitCode);
            var registry = new KnowledgeWorkspaceRegistry(main);
            var source = registry.Main!;
            Scalar(source, $"""
                INSERT INTO knowledge_changes(operation,reference,revision,change_kind,changed_at)
                VALUES('reviewed','concept:seed',3,'review','{EventTime}');
                INSERT INTO knowledge_reviews VALUES(last_insert_rowid(),'local','{doc.Id}',3,'{EventTime}','accurate','local','[]','agent',null);
                """);
            var right = CommitEvent(main, doc with { Revision = 2, Title = "Right" }, seed.Id);
            RunGit(main, "worktree", "add", "--quiet", "-b", "snapshot", linked);
            var snapshot = registry.Register(linked);
            var copied = KnowledgeWorkspaceBootstrap.Initialize(registry, snapshot.Id);
            Assert.True(copied.UsedSnapshot);
            Assert.Equal(doc.Id, Assert.Single(copied.Conflicts));
            RunGit(folder, "clone", "--quiet", main, fresh);
            Assert.Equal(0, RunLegacyInit(fresh).ExitCode);
            Assert.Equal(doc.Id, Assert.Single(KnowledgeWorkspaceBootstrap.Initialize(registry, source.Id).Conflicts));
            var clone = new KnowledgeWorkspaceRegistry(fresh).Main!;
            var workspaces = new[] { source, snapshot, clone };
            foreach (var workspace in workspaces)
            {
                Assert.Equal("Seed", Scalar(workspace, "SELECT title FROM knowledge_documents WHERE owner='concept'"));
                Assert.Equal("Body", Scalar(workspace, "SELECT markdown FROM knowledge_documents WHERE owner='concept'"));
                Assert.Equal("architecture", Scalar(workspace, "SELECT type FROM knowledge_types"));
                Assert.Equal("guide", Scalar(workspace, "SELECT tag FROM knowledge_document_tags"));
                Assert.Equal("src/Example.cs", Scalar(workspace, "SELECT resource FROM knowledge_document_sources"));
                Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_revisions WHERE reference='concept:seed' AND revision=1"));
                Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_revision_tags WHERE revision=1 AND tag='guide'"));
                Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_revision_sources WHERE revision=1 AND resource='src/Example.cs'"));
                Assert.Equal(1L, Scalar(workspace, "SELECT count(*) FROM knowledge_revisions WHERE reference='concept:seed'"));
                Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM knowledge_edges"));
                Assert.Equal(0L, Scalar(workspace, "SELECT count(*) FROM knowledge_revision_tags WHERE tag = 'left'"));
                Assert.Equal(2L, Scalar(workspace, "SELECT count(*) FROM knowledge_event_heads"));
            }

            var resolved = CommitEvent(main, doc with { Revision = 4, Title = "Resolved" }, laterLeft.Id, right.Id);
            RunGit(linked, "merge", "--ff-only", RunGit(main, "rev-parse", "HEAD").Trim());
            RunGit(fresh, "pull", "--ff-only");
            foreach (var workspace in workspaces)
            {
                Assert.Equal(0, RunLegacyInit(workspace.Root).ExitCode);
                Assert.Equal("Resolved", Scalar(workspace, "SELECT title FROM knowledge_documents WHERE owner='concept'"));
                Assert.Equal("1,4", Scalar(workspace,
                    "SELECT group_concat(revision) FROM (SELECT revision FROM knowledge_revisions WHERE reference='concept:seed' ORDER BY revision)"));
                Assert.Equal(resolved.Id, Scalar(workspace, "SELECT event_id FROM knowledge_event_heads"));
            }
            Assert.Equal(1L, Scalar(source, "SELECT count(*) FROM knowledge_reviews"));
            Assert.Equal(0L, Scalar(snapshot, "SELECT count(*) FROM knowledge_reviews"));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static WorkspaceDocumentState Seed() => new(Guid.NewGuid(), "concept:seed", "Concept", "Body",
        "Seed", "Description", "Stable", 1, EventTime, null, Convert.ToHexStringLower(SHA256.HashData("Body"u8)),
        "architecture", ["guide"], [new("src/Example.cs", "src", "Example")], [], []);

    private KnowledgeEventFile CommitEvent(string root, WorkspaceDocumentState doc, params string[] parents)
    {
        var file = KnowledgeEventCodec.Encode(new(doc, parents));
        var directory = Directory.CreateDirectory(Path.Combine(root, KnowledgeGitEvents.DirectoryName));
        File.WriteAllBytes(Path.Combine(directory.FullName, file.Id), file.Bytes);
        RunGit(root, "add", "--", KnowledgeGitEvents.DirectoryName);
        RunGit(root, "commit", "--quiet", "-m", "Add knowledge event");
        return file;
    }

    private static object? Scalar(KnowledgeWorkspace workspace, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = workspace.DatabasePath, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
