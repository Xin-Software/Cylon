using System.Net.Http.Json;
using System.Text.Json;
using Cylon.Cli;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Cli;

public sealed partial class StartCommandTests
{
    [Fact]
    public async Task ApiChangesOnTwoBranchesResolveAndReplayThroughGit()
    {
        var directory = CreateTestDirectory();
        var main = Path.Combine(directory, "main");
        var linked = Path.Combine(directory, "linked");
        const string reference = "concept:verification/fork";
        const string read = "/api/knowledge/documents/by-reference?reference=" + reference;
        CreateRepository(main);
        void Git(string root, params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["CYLON_TEST_USER_CONTROL"] = _hostControlDirectory;
            start.Environment["CYLON_HOME"] = _hostControlDirectory;
            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
            _ = output.GetAwaiter().GetResult();
        }
        try
        {
            Git(main, "config", "core.autocrlf", "true");
            Assert.Equal(0, RunCli(main, command: "init").ExitCode);
            Git(main, "config", "--local", "cylon.knowledgeHookCli", HostLifecycleTests.ProbePath);
            var project = RunCli(main, command: "project current").Output.Split('\t')[0];
            var start = RunCli(main);
            Assert.True(start.ExitCode == 0, start.Error);
            var address = ReadAddress(start.Output);
            using var left = Client(main);
            var create = await left.PostAsJsonAsync("/api/knowledge/concepts", new
            {
                reference, markdown = "First\r\nSecond", title = "Seed", description = "", type = "guidance",
                tags = Array.Empty<string>(), sources = Array.Empty<string>(), lifecycle = "stable",
                attribution = new { kind = "agent" }
            });
            create.EnsureSuccessStatusCode();
            var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Git(main, "commit", "--allow-empty", "-m", "Seed the document");
            Git(main, "worktree", "add", "-b", "fork", linked);
            Assert.Equal(0, RunCli(linked, command: "init").ExitCode);
            Git(main, "config", "--local", "cylon.knowledgeHookCli", HostLifecycleTests.ProbePath);
            using var right = Client(linked);
            await Edit(left, "Left", System.Net.HttpStatusCode.OK);
            await Edit(right, "Right", System.Net.HttpStatusCode.OK);
            Git(main, "commit", "--allow-empty", "-m", "Commit left");
            Git(linked, "commit", "--allow-empty", "-m", "Commit right");

            var leftBranch = GitBranch(main);
            var leftLeaf = Leaf(main, "Left");
            var rightLeaf = Leaf(linked, "Right");
            Git(main, "merge", "--no-ff", "--no-edit", "fork");
            var duringFork = await left.GetFromJsonAsync<JsonElement>(read);
            Assert.Equal("Seed", duringFork.GetProperty("title").GetString());
            await Edit(left, "Blocked", System.Net.HttpStatusCode.Conflict);
            var resolution = RunCli(main, command: $"knowledge resolve {rightLeaf} {leftLeaf}");
            Assert.True(resolution.ExitCode == 0, resolution.Error);
            Git(main, "commit", "--allow-empty", "-m", "Resolve the fork");
            Git(linked, "merge", "--ff-only", leftBranch);
            foreach (var client in new[] { left, right })
            {
                var result = await client.GetFromJsonAsync<JsonElement>(read);
                Assert.Equal("Right", result.GetProperty("title").GetString());
                Assert.Equal(3, result.GetProperty("revision").GetInt32());
            }

            HttpClient Client(string root)
            {
                var client = new HttpClient { BaseAddress = address };
                client.DefaultRequestHeaders.Add("X-Cylon-Project", project);
                client.DefaultRequestHeaders.Add("X-Cylon-Workspace", RunCli(root, command: "workspace").Output.Trim());
                client.DefaultRequestHeaders.Add("Origin", address.GetLeftPart(UriPartial.Authority));
                return client;
            }

            async Task Edit(HttpClient client, string title, System.Net.HttpStatusCode expected)
            {
                using var current = await client.GetAsync(read);
                current.EnsureSuccessStatusCode();
                using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/knowledge/concepts/{id}");
                request.Headers.IfMatch.Add(current.Headers.ETag!);
                request.Content = JsonContent.Create(new { title, markdown = "First\r\nSecond", description = "",
                    type = "guidance", tags = Array.Empty<string>(), sources = Array.Empty<string>(), lifecycle = "stable",
                    attribution = new { kind = "agent" } });
                using var saved = await client.SendAsync(request);
                Assert.Equal(expected, saved.StatusCode);
            }
        }
        finally
        {
            await StopApiIfOwnedAsync(main);
            Directory.Delete(directory, recursive: true);
        }

        static string GitBranch(string root)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, ArgumentList = { "branch", "--show-current" } };
            using var process = System.Diagnostics.Process.Start(start)!;
            var branch = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return branch;
        }

        static string Leaf(string root, string title) => KnowledgeGitEvents.ReadCommitted(root)
            .Single(file => KnowledgeEventCodec.Decode(file).Document.Title == title).Id;
    }
}
