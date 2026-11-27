using System.Diagnostics;
using System.Net.Http.Json;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Cli;

internal static class KnowledgeSyncClient
{
    public static Guid Synchronize(string workingDirectory, TextWriter error)
        => Synchronize(workingDirectory, error, out _, out _);

    public static Guid Synchronize(string workingDirectory, TextWriter error, out IReadOnlyList<string> eventIds, out Action verifyCheckout, string[]? resolution = null)
    {
        var root = RepositoryInitializer.ResolveCurrentRoot(workingDirectory);
        var branch = CurrentBranch(root);
        var common = RepositoryInitializer.ResolveCommonDirectory(root);
        HostLifecycle.Start();
        var address = HostLifecycle.StartHostApi() ?? throw new ApiStartException("The host API is unavailable.");
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Add("Origin", address.TrimEnd('/'));
        using var linkResponse = client.GetAsync($"/api/projects/checkouts?commonDirectory={Uri.EscapeDataString(common)}").GetAwaiter().GetResult();
        EnsureSuccess(linkResponse);
        var link = linkResponse.Content.ReadFromJsonAsync<CheckoutProject>().GetAwaiter().GetResult()
            ?? throw new ApiStartException("The checkout response is invalid.");
        client.DefaultRequestHeaders.Add("X-Cylon-Project", link.ProjectId.ToString("D"));
        using var listResponse = client.GetAsync("/api/workspaces").GetAwaiter().GetResult();
        EnsureSuccess(listResponse);
        var list = listResponse.Content.ReadFromJsonAsync<WorkspaceList>().GetAwaiter().GetResult()
            ?? throw new ApiStartException("The workspace response is invalid.");
        var workspace = list.Items.SingleOrDefault(item => item.Branch == branch)
            ?? throw new InitializationException("Initialize the knowledge workspace on this branch with 'cylon init'.");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString("D"));
        var attribution = new { kind = "agent", label = "cylon-cli" };
        var committed = KnowledgeGitEvents.ReadCommitted(root, out var commit);
        using var response = client.PostAsJsonAsync("/api/knowledge/sync", new { events = committed, attribution }).GetAwaiter().GetResult();
        EnsureSuccess(response);
        var result = response.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>().GetAwaiter().GetResult()
            ?? throw new ApiStartException("The knowledge synchronization response is invalid.");
        void VerifyCheckout()
        {
            if (CurrentBranch(root) != branch || KnowledgeGitEvents.ReadHead(root) != commit)
                throw new InitializationException("The branch or commit changed during knowledge synchronization.");
        }
        VerifyCheckout();
        if (resolution is { Length: > 0 })
        {
            var replay = KnowledgeEventReplay.Replay(result.Events);
            var leaves = replay.Leaves.Values.SingleOrDefault(ids => ids.Contains(resolution[0]));
            if (leaves == null || leaves.Count < 2)
                throw new InvalidDataException("The selected event is not a conflicted leaf.");
            if (resolution.Length > 1 && !leaves.ToHashSet(StringComparer.Ordinal).SetEquals(resolution))
                throw new InvalidDataException("The supplied events do not match the current conflicting leaves.");
            VerifyCheckout();
            using var resolve = client.PostAsJsonAsync("/api/knowledge/sync/resolve", new { chosenLeaf = resolution[0], attribution }).GetAwaiter().GetResult();
            EnsureSuccess(resolve);
            result = resolve.Content.ReadFromJsonAsync<CentralKnowledgeSyncResult>().GetAwaiter().GetResult()
                ?? throw new ApiStartException("The knowledge resolution response is invalid.");
            VerifyCheckout();
        }
        KnowledgeEventReplay.Replay(result.Events);
        var returned = result.Events.ToDictionary(file => file.Id, StringComparer.Ordinal);
        if (committed.Any(file => !returned.TryGetValue(file.Id, out var match) || !file.Bytes.AsSpan().SequenceEqual(match.Bytes)))
            throw new InvalidDataException("The synchronization response omitted a committed event.");
        var directory = Path.Combine(root, KnowledgeGitEvents.DirectoryName);
        if (result.Events.Count > 0)
        {
            Directory.CreateDirectory(directory);
            if (new DirectoryInfo(directory).LinkTarget != null) throw new IOException("The event directory cannot be a symbolic link.");
            foreach (var file in result.Events)
            {
                VerifyCheckout();
                KnowledgeWorkspaceOutbox.WriteImmutableFile(directory, file);
            }
        }
        VerifyCheckout();
        var sources = KnowledgeGitEvents.ReadSources(root, commit, result.SourcePaths);
        VerifyCheckout();
        using var completion = client.PostAsJsonAsync("/api/knowledge/sync/complete", new { result.Snapshot, sources, attribution }).GetAwaiter().GetResult();
        EnsureSuccess(completion);
        VerifyCheckout();
        foreach (var conflict in result.Conflicts) error.WriteLine($"Knowledge document {conflict:D} has conflicting event histories.");
        eventIds = result.Events.Select(file => file.Id).ToArray();
        verifyCheckout = VerifyCheckout;
        return workspace.Id;
    }

    internal static string CurrentBranch(string root)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("symbolic-ref"); start.ArgumentList.Add("--quiet"); start.ArgumentList.Add("--short"); start.ArgumentList.Add("HEAD");
        using var process = Process.Start(start) ?? throw new IOException("Git did not start.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InitializationException($"A named Git branch is required. {error.Trim()}");
        return output.TrimEnd('\r', '\n');
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new ApiStartException($"Knowledge synchronization API returned HTTP {(int)response.StatusCode}: {response.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
    }

    private sealed record CheckoutProject(Guid ProjectId);
    private sealed record Workspace(Guid Id, string Branch);
    private sealed record WorkspaceList(Workspace[] Items);
}
