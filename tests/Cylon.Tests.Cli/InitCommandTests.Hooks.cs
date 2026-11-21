using Cylon.Cli;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Cli;

public sealed partial class InitCommandTests
{
    [Fact]
    public void HooksStageTheirWorkspaceAcknowledgeTheCommitAndResolveMergedLeaves()
    {
        var folder = CreateTestDirectory();
        var main = Path.Combine(folder, "main");
        var linked = Path.Combine(folder, "linked");
        try
        {
            CreateRepository(main);
            var state = Seed();
            var seed = CommitEvent(main, state);
            RunGit(main, "worktree", "add", "--quiet", "-b", "linked", linked);
            Assert.Equal(0, RunCli(main).ExitCode);
            Assert.Equal(0, RunCli(linked).ExitCode);
            var registry = new KnowledgeWorkspaceRegistry(main);
            var left = registry.Main!;
            var right = registry.Find(linked)!;
            var leftEvent = Pending(left, state with { Revision = 2, Title = "Left" }, seed.Id);
            var rightEvent = Pending(right, state with { Revision = 2, Title = "Right" }, seed.Id);
            KnowledgeWorkspaceBootstrap.Initialize(registry, left.Id);
            KnowledgeWorkspaceBootstrap.Initialize(registry, right.Id);

            var unrelated = Path.Combine(main, "unrelated");
            File.WriteAllText(unrelated, "Do not stage.");
            RunGit(main, "commit", "--allow-empty", "--no-verify", "-m", "Leave outbox pending");
            Assert.Equal(1L, Scalar(left, "SELECT COUNT(*) FROM knowledge_outbox"));
            RunGit(main, "commit", "--allow-empty", "-m", "Capture left");
            Assert.Equal(0L, Scalar(left, "SELECT COUNT(*) FROM knowledge_outbox"));
            Assert.Equal(1L, Scalar(right, "SELECT COUNT(*) FROM knowledge_outbox"));
            Assert.Equal("knowledge-events/" + leftEvent.Id,
                RunGit(main, "diff-tree", "--no-commit-id", "--name-only", "-r", "HEAD").Trim());
            RunGit(main, "hook", "run", "post-commit");
            Assert.Equal(2L, Scalar(left, "SELECT COUNT(*) FROM knowledge_applied_events"));
            RunGit(linked, "commit", "--allow-empty", "-m", "Capture right");
            Assert.Equal(0L, Scalar(right, "SELECT COUNT(*) FROM knowledge_outbox"));

            var merged = RunGitResult(main, ["merge", "--no-ff", "--no-edit", "linked"]);
            Assert.True(merged.ExitCode == 0, merged.Error);
            Assert.Contains(leftEvent.Id, merged.Error);
            Assert.Contains(rightEvent.Id, merged.Error);
            Assert.Equal(2L, Scalar(left, "SELECT COUNT(*) FROM knowledge_event_heads"));

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, Program.Execute(["knowledge", "resolve", rightEvent.Id, leftEvent.Id], main, output, error));
            RunGit(main, "commit", "--allow-empty", "-m", "Select right");
            var resolved = Assert.Single(KnowledgeGitEvents.ReadCommitted(main)
                .Select(KnowledgeEventCodec.Decode), e => e.Parents.Count == 2);
            Assert.Contains(leftEvent.Id, resolved.Parents);
            Assert.Contains(rightEvent.Id, resolved.Parents);
            Assert.Equal("Right", Scalar(left, "SELECT title FROM knowledge_documents"));
            Assert.Equal(0L, Scalar(left, "SELECT COUNT(*) FROM knowledge_outbox"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void InvalidPendingAndInvalidStagedEventsStopTheCommit()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            Assert.Equal(0, RunCli(root).ExitCode);
            var workspace = new KnowledgeWorkspaceRegistry(root).Main!;
            var head = RunGit(root, "rev-parse", "HEAD");
            var bad = Pending(workspace, Seed() with { Revision = 2 }, new string('a', 64));
            var failed = RunGitResult(root, ["commit", "--allow-empty", "-m", "Missing parent"]);
            Assert.NotEqual(0, failed.ExitCode);
            Assert.Contains("absent parent", failed.Error);
            Assert.Equal(head, RunGit(root, "rev-parse", "HEAD"));
            Assert.Equal(1L, Scalar(workspace, "SELECT COUNT(*) FROM knowledge_outbox"));

            File.WriteAllText(Path.Combine(root, KnowledgeGitEvents.DirectoryName, bad.Id), "corrupt");
            failed = RunGitResult(root, ["commit", "--allow-empty", "-m", "Corrupt export"]);
            Assert.NotEqual(0, failed.ExitCode);
            Assert.Contains("differs from the pending event", failed.Error);
            Assert.Equal(head, RunGit(root, "rev-parse", "HEAD"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RepeatedInstallKeepsExistingHooksAndTheirExitStatus()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            var custom = Directory.CreateDirectory(Path.Combine(root, "user hooks"));
            var hook = Path.Combine(custom.FullName, "pre-commit");
            File.WriteAllText(hook, "#!/bin/sh\necho user-check >&2\nexit 1\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            RunGit(root, "config", "core.hooksPath", custom.Name);
            var contents = File.ReadAllText(hook);
            for (var i = 0; i < 2; i++)
            {
                var initialized = RunCli(root);
                Assert.True(initialized.ExitCode == 0, initialized.Error);
            }
            var result = RunGitResult(root, ["commit", "--allow-empty", "-m", "Refused"]);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("user-check", result.Error);
            Assert.Equal(contents, File.ReadAllText(hook));
            Assert.Equal(custom.Name, RunGit(root, "config", "core.hooksPath").Trim());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void InitRefreshesAnEarlierInstalledTemplate()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            Assert.Equal(0, RunCli(root).ExitCode);
            var path = GetGitPath(root, "hooks/post-merge");
            var current = File.ReadAllText(path);
            const string earlier = "#!/bin/sh\n# Earlier installed Cylon template\nexit 0\n";
            File.WriteAllText(path, earlier);
            File.WriteAllText(GetGitPath(root, "cylon-knowledge-hooks/installed-template"), earlier);
            Assert.Equal(0, RunCli(root).ExitCode);
            Assert.Equal(current, File.ReadAllText(path));
        }
        finally { Directory.Delete(root, true); }
    }

    private static KnowledgeEventFile Pending(KnowledgeWorkspace workspace, WorkspaceDocumentState document, params string[] parents)
    {
        var file = KnowledgeEventCodec.Encode(new(document, parents));
        Scalar(workspace, $"INSERT INTO knowledge_outbox VALUES ('{file.Id}',X'{Convert.ToHexString(file.Bytes)}')");
        return file;
    }
}
