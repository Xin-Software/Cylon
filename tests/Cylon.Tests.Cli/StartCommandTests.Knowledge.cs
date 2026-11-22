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
        try
        {
            RunGit(main, "config", "core.autocrlf", "true");
            Assert.Equal(0, RunCli(main, command: "init").ExitCode);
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
            RunGit(main, "commit", "--allow-empty", "-m", "Seed the document");
            RunGit(main, "worktree", "add", "-b", "fork", linked);
            Assert.Equal(0, RunCli(linked, command: "init").ExitCode);
            using var right = Client(linked);
            await Edit(left, "Left", System.Net.HttpStatusCode.OK);
            await Edit(right, "Right", System.Net.HttpStatusCode.OK);
            RunGit(main, "commit", "--allow-empty", "-m", "Commit left");
            RunGit(linked, "commit", "--allow-empty", "-m", "Commit right");

            var leftBranch = new KnowledgeWorkspaceRegistry(main).Main!.Branch;
            var leftLeaf = Leaf(main, "Left");
            var rightLeaf = Leaf(linked, "Right");
            RunGit(main, "merge", "--no-ff", "--no-edit", "fork");
            var duringFork = await left.GetFromJsonAsync<JsonElement>(read);
            Assert.Equal("Seed", duringFork.GetProperty("title").GetString());
            await Edit(left, "Blocked", System.Net.HttpStatusCode.Conflict);
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.True(Program.Execute(["knowledge", "resolve", rightLeaf, leftLeaf], main, output, error) == 0, error.ToString());
            RunGit(main, "commit", "--allow-empty", "-m", "Resolve the fork");
            RunGit(linked, "merge", "--ff-only", leftBranch);
            foreach (var client in new[] { left, right })
            {
                var result = await client.GetFromJsonAsync<JsonElement>(read);
                Assert.Equal("Right", result.GetProperty("title").GetString());
                Assert.Equal(3, result.GetProperty("revision").GetInt32());
            }

            HttpClient Client(string root)
            {
                var client = new HttpClient { BaseAddress = address };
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

        static string Leaf(string root, string title) => KnowledgeGitEvents.ReadCommitted(root)
            .Single(file => KnowledgeEventCodec.Decode(file).Document.Title == title).Id;
    }
}
