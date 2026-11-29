using Cylon.Cli;
using System.Net.Http.Json;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Cli;

public sealed partial class InitCommandTests
{
    [Fact]
    public void InstalledHookUsesCurrentCommandAfterVersionChanges()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            Assert.Equal(0, RunCli(root).ExitCode);
            KnowledgeHooks.Install(root);
            Assert.Equal("cylon", RunGit(root, "config", "--local", "cylon.knowledgeHookCli").Trim());
            if (OperatingSystem.IsWindows()) return;

            var commands = Directory.CreateDirectory(Path.Combine(root, "commands"));
            var command = Path.Combine(commands.FullName, "cylon");
            var marker = Path.Combine(root, "hook-called");
            File.WriteAllText(command, "#!/bin/sh\nprintf 'first %s\\n' \"$*\" > hook-called\n");
            File.SetUnixFileMode(command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RunHook();
            Assert.Equal("first knowledge hook pre-commit", File.ReadAllText(marker).Trim());
            File.Delete(command);
            File.WriteAllText(command, "#!/bin/sh\nprintf 'updated %s\\n' \"$*\" > hook-called\n");
            File.SetUnixFileMode(command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RunHook();
            Assert.Equal("updated knowledge hook pre-commit", File.ReadAllText(marker).Trim());

            void RunHook()
            {
                var start = new System.Diagnostics.ProcessStartInfo("git")
                {
                    WorkingDirectory = root,
                    RedirectStandardError = true,
                    ArgumentList = { "hook", "run", "pre-commit" }
                };
                start.Environment["PATH"] = commands.FullName + Path.PathSeparator + start.Environment["PATH"];
                using var process = System.Diagnostics.Process.Start(start)!;
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HooksStageCentralEventsAndPreserveUnrelatedFiles()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            var init = RunCli(root);
            Assert.True(init.ExitCode == 0, init.Error);
            var project = init.Output.Split('\t')[0];
            var workspace = RunCommand(root, "workspace");
            Assert.Equal(0, workspace.ExitCode);
            var started = RunCommand(root, "start");
            Assert.Equal(0, started.ExitCode);
            var address = started.Output.Split('\'')[1];
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Add("Origin", address);
            client.DefaultRequestHeaders.Add("X-Cylon-Project", project);
            client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Output.Trim());
            using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new
            {
                reference = "concept:test/hook", markdown = "# Hook", title = "Hook", description = "",
                type = "guidance", attribution = new { kind = "agent" }
            });
            created.EnsureSuccessStatusCode();
            File.WriteAllText(Path.Combine(root, "unrelated"), "Keep unstaged.");
            RunGit(root, "commit", "--allow-empty", "-m", "Export central event");
            var events = KnowledgeGitEvents.ReadCommitted(root);
            Assert.Single(events);
            Assert.Contains("knowledge-events/" + events[0].Id,
                RunGit(root, "diff-tree", "--no-commit-id", "--name-only", "-r", "HEAD"));
            Assert.Contains("?? unrelated", RunGit(root, "status", "--porcelain"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void InvalidStagedEventsStopTheCommit()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            Assert.Equal(0, RunCli(root).ExitCode);
            var head = RunGit(root, "rev-parse", "HEAD");
            var bad = KnowledgeEventCodec.Encode(new(Seed() with { Revision = 2 }, [new string('a', 64)]));
            Directory.CreateDirectory(Path.Combine(root, KnowledgeGitEvents.DirectoryName));
            File.WriteAllBytes(Path.Combine(root, KnowledgeGitEvents.DirectoryName, bad.Id), bad.Bytes);
            RunGit(root, "add", "--", KnowledgeGitEvents.DirectoryName);
            var failed = RunGitResult(root, ["commit", "--allow-empty", "-m", "Missing parent"]);
            Assert.NotEqual(0, failed.ExitCode);
            Assert.Contains("absent parent", failed.Error);
            Assert.Equal(head, RunGit(root, "rev-parse", "HEAD"));
            File.WriteAllText(Path.Combine(root, KnowledgeGitEvents.DirectoryName, bad.Id), "corrupt");
            RunGit(root, "add", "--", KnowledgeGitEvents.DirectoryName);
            failed = RunGitResult(root, ["commit", "--allow-empty", "-m", "Corrupt event"]);
            Assert.NotEqual(0, failed.ExitCode);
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

}
