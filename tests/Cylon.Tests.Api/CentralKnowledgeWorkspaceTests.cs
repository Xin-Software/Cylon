using System.Net;
using System.Net.Http.Json;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Tests.Api;

public sealed class CentralKnowledgeWorkspaceTests
{
    [Fact]
    public async Task Project_and_branch_select_isolated_workspaces_without_checkouts()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        Directory.Delete(factory.WorkspaceRoot, recursive: true);
        async Task<Guid> Project(string name)
        {
            using var response = await client.PostAsJsonAsync("/api/projects", new { name, attribution = new { kind = "agent" } });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Identity>())!.Id;
        }
        async Task<Workspace> Register(Guid project, string branch)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/workspaces")
            { Content = JsonContent.Create(new { branch, attribution = new { kind = "agent" } }) };
            request.Headers.Add("X-Cylon-Project", project.ToString());
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Workspace>())!;
        }
        async Task<HttpStatusCode> Read(Guid project, Guid workspace)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/knowledge/documents");
            request.Headers.Add("X-Cylon-Project", project.ToString());
            request.Headers.Add("X-Cylon-Workspace", workspace.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        var first = await Project("First");
        var second = await Project("Second");
        var main = await Register(first, "main");
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Register(first, "main"))),
            workspace => Assert.Equal(main.Id, workspace.Id));
        using (var listRequest = new HttpRequestMessage(HttpMethod.Get, "/api/workspaces"))
        {
            listRequest.Headers.Add("X-Cylon-Project", first.ToString());
            using var listResponse = await client.SendAsync(listRequest);
            var list = await listResponse.Content.ReadFromJsonAsync<WorkspaceList>();
            Assert.Equal(main.Id, Assert.Single(list!.Items).Id);
        }
        var feature = await Register(first, "feature");
        var other = await Register(second, "main");
        Assert.NotEqual(main.Id, feature.Id);
        Assert.NotEqual(main.Id, other.Id);
        using (var write = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/concepts")
        {
            Content = JsonContent.Create(new { reference = "concept:test/isolated", markdown = "# Isolated", title = "Isolated", description = "", type = "guidance", attribution = new { kind = "agent" } })
        })
        {
            write.Headers.Add("X-Cylon-Project", first.ToString());
            write.Headers.Add("X-Cylon-Workspace", main.Id.ToString());
            using var result = await client.SendAsync(write);
            Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        }
        async Task<HttpStatusCode> Find(Guid project, Guid workspace)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/knowledge/documents/by-reference?reference=concept%3Atest%2Fisolated");
            request.Headers.Add("X-Cylon-Project", project.ToString());
            request.Headers.Add("X-Cylon-Workspace", workspace.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Find(first, main.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Find(first, feature.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Find(second, other.Id));
        Assert.Equal(HttpStatusCode.OK, await Read(first, main.Id));
        Assert.Equal(HttpStatusCode.OK, await Read(first, feature.Id));
        Assert.Equal(HttpStatusCode.NotFound, await Read(second, main.Id));
    }

    [Fact]
    public async Task Synchronization_exports_pending_events_without_a_checkout()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Sync", attribution = new { kind = "agent" } });
        var project = (await projectResponse.Content.ReadFromJsonAsync<Identity>())!.Id;
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
        using var workspaceResponse = await client.PostAsJsonAsync("/api/workspaces", new { branch = "main", attribution = new { kind = "agent" } });
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<Workspace>())!;
        client.DefaultRequestHeaders.Remove("X-Cylon-Workspace");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString());
        using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new { reference = "concept:test/sync", markdown = "# Sync", title = "Sync", description = "", type = "guidance", attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var sync = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        using var result = System.Text.Json.JsonDocument.Parse(await sync.Content.ReadAsStringAsync());
        Assert.Single(result.RootElement.GetProperty("events").EnumerateArray());
    }

    [Fact]
    public async Task Workspace_freshness_changes_only_after_the_client_finishes_exporting()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Freshness", attribution = new { kind = "agent" } });
        var project = (await projectResponse.Content.ReadFromJsonAsync<Identity>())!.Id;
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
        var request = new { branch = "main", attribution = new { kind = "agent" } };
        using var workspaceResponse = await client.PostAsJsonAsync("/api/workspaces", request);
        workspaceResponse.EnsureSuccessStatusCode();
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<Workspace>())!;
        Assert.Null(workspace.LastSynchronizedAt);
        client.DefaultRequestHeaders.Remove("X-Cylon-Workspace");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString());
        using var sync = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), request.attribution });
        sync.EnsureSuccessStatusCode();
        var snapshot = (await sync.Content.ReadFromJsonAsync<SyncResult>())!.Snapshot;
        var beforeExport = await client.GetFromJsonAsync<WorkspaceList>("/api/workspaces");
        Assert.Null(Assert.Single(beforeExport!.Items).LastSynchronizedAt);
        var started = DateTimeOffset.UtcNow;
        using var complete = await client.PostAsJsonAsync("/api/knowledge/sync/complete", new { snapshot, sources = Array.Empty<object>(), request.attribution });
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        var afterExport = await client.GetFromJsonAsync<WorkspaceList>("/api/workspaces");
        var synchronized = Assert.Single(afterExport!.Items).LastSynchronizedAt;
        Assert.NotNull(synchronized);
        Assert.InRange(synchronized.Value, started, DateTimeOffset.UtcNow);
        using var registeredAgain = await client.PostAsJsonAsync("/api/workspaces", request);
        Assert.Equal(synchronized, (await registeredAgain.Content.ReadFromJsonAsync<Workspace>())!.LastSynchronizedAt);
    }

    [Fact]
    public async Task Completion_rejects_an_export_after_a_central_edit_with_the_same_sources()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        var attribution = new { kind = "agent" };
        using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Snapshot", attribution });
        var project = (await projectResponse.Content.ReadFromJsonAsync<Identity>())!.Id;
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
        using var workspaceResponse = await client.PostAsJsonAsync("/api/workspaces", new { branch = "main", attribution });
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<Workspace>())!;
        client.DefaultRequestHeaders.Remove("X-Cylon-Workspace");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString());

        async Task<SyncResult> Reconcile()
        {
            using var response = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), attribution });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<SyncResult>())!;
        }

        Task<HttpResponseMessage> Complete(SyncResult snapshot) => client.PostAsJsonAsync("/api/knowledge/sync/complete",
            new { snapshot.Snapshot, sources = Array.Empty<object>(), attribution });

        var before = await Reconcile();
        using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new
        {
            reference = "concept:test/concurrent-edit", markdown = "# Concurrent edit", title = "Concurrent edit",
            description = "", type = "guidance", attribution
        });
        created.EnsureSuccessStatusCode();
        using var rejected = await Complete(before);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Contains("knowledge_snapshot_changed", await rejected.Content.ReadAsStringAsync());
        var workspaces = await client.GetFromJsonAsync<WorkspaceList>("/api/workspaces");
        Assert.Null(Assert.Single(workspaces!.Items).LastSynchronizedAt);
        var after = await Reconcile();
        Assert.Single(after.Events);
        Assert.Empty(after.SourcePaths);
        using var completed = await Complete(after);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Fact]
    public async Task Synchronization_rebuilds_repository_source_search_without_a_checkout()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        Directory.Delete(factory.WorkspaceRoot, recursive: true);
        var attribution = new { kind = "agent" };
        using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Sources", attribution });
        var project = (await projectResponse.Content.ReadFromJsonAsync<Identity>())!.Id;
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
        using var workspaceResponse = await client.PostAsJsonAsync("/api/workspaces", new { branch = "main", attribution });
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<Workspace>())!;
        client.DefaultRequestHeaders.Remove("X-Cylon-Workspace");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString());
        const string path = "src/Example.cs";
        using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new
        {
            reference = "concept:test/source", markdown = "# Source", title = "Source", description = "",
            type = "guidance", sources = new[] { new { resource = path } }, attribution
        });
        created.EnsureSuccessStatusCode();
        using var sync = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), attribution });
        sync.EnsureSuccessStatusCode();
        var snapshot = (await sync.Content.ReadFromJsonAsync<SyncResult>())!;
        Assert.Equal([path], snapshot.SourcePaths);
        using var invalid = await client.PostAsJsonAsync("/api/knowledge/sync/complete", new
        {
            snapshot.Snapshot, sources = new[] { new { path = "unreferenced.txt", state = "current", content = "ignored" } }, attribution
        });
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
        using var complete = await client.PostAsJsonAsync("/api/knowledge/sync/complete", new
        {
            snapshot.Snapshot, sources = new[] { new { path, state = "current", content = "quartzneedle" } }, attribution
        });
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        using var source = await client.GetAsync("/api/knowledge/documents/by-reference?reference=source%3Asrc%2FExample.cs");
        source.EnsureSuccessStatusCode();
        Assert.Contains("quartzneedle", await source.Content.ReadAsStringAsync());
        using var search = await client.PostAsJsonAsync("/api/knowledge/search", new { text = "quartzneedle", mode = "keyword" });
        search.EnsureSuccessStatusCode();
        Assert.Contains("source:src/Example.cs", await search.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Synchronization_preserves_divergent_events_and_rejects_edits()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        using var projectResponse = await client.PostAsJsonAsync("/api/projects", new { name = "Fork", attribution = new { kind = "agent" } });
        var project = (await projectResponse.Content.ReadFromJsonAsync<Identity>())!.Id;
        client.DefaultRequestHeaders.Add("X-Cylon-Project", project.ToString());
        using var workspaceResponse = await client.PostAsJsonAsync("/api/workspaces", new { branch = "main", attribution = new { kind = "agent" } });
        var workspace = (await workspaceResponse.Content.ReadFromJsonAsync<Workspace>())!;
        client.DefaultRequestHeaders.Remove("X-Cylon-Workspace");
        client.DefaultRequestHeaders.Add("X-Cylon-Workspace", workspace.Id.ToString());
        using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new { reference = "concept:test/fork", markdown = "# Fork", title = "Fork", description = "", type = "guidance", attribution = new { kind = "agent" } });
        var identity = (await created.Content.ReadFromJsonAsync<Identity>())!;
        using var review = new HttpRequestMessage(HttpMethod.Post, $"/api/knowledge/concepts/{identity.Id:D}/reviews")
        {
            Content = JsonContent.Create(new { outcome = "accurate", summary = "Root reviewed.", findings = Array.Empty<object>(), attribution = new { kind = "agent" } })
        };
        review.Headers.TryAddWithoutValidation("If-Match", created.Headers.ETag!.Tag);
        using var recorded = await client.SendAsync(review);
        recorded.EnsureSuccessStatusCode();
        using var initial = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), attribution = new { kind = "agent" } });
        var root = Assert.Single((await initial.Content.ReadFromJsonAsync<SyncResult>())!.Events);
        var state = KnowledgeEventCodec.Decode(root).Document;
        var left = KnowledgeEventCodec.Encode(new(state with { Revision = 2, Title = "Left" }, [root.Id]));
        var right = KnowledgeEventCodec.Encode(new(state with { Revision = 2, Title = "Right" }, [root.Id]));
        var uploads = await Task.WhenAll(new[] { left, right }.Select(file =>
            client.PostAsJsonAsync("/api/knowledge/sync", new { events = new[] { file }, attribution = new { kind = "agent" } })));
        foreach (var upload in uploads)
        {
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
            var snapshot = (await upload.Content.ReadFromJsonAsync<SyncResult>())!;
            var replay = KnowledgeEventReplay.Replay(snapshot.Events);
            var expected = replay.Leaves.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key).Order();
            Assert.Equal(expected, snapshot.Conflicts.Order());
            upload.Dispose();
        }
        for (var index = 0; index < 30; index++)
        {
            var seed = state with { Id = Guid.NewGuid(), Reference = $"concept:test/race-{index}" };
            var raceRoot = KnowledgeEventCodec.Encode(new(seed, []));
            using var seeded = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = new[] { raceRoot }, attribution = new { kind = "agent" } });
            seeded.EnsureSuccessStatusCode();
            var raceLeft = KnowledgeEventCodec.Encode(new(seed with { Revision = 2, Title = "Left" }, [raceRoot.Id]));
            var raceRight = KnowledgeEventCodec.Encode(new(seed with { Revision = 2, Title = "Right" }, [raceRoot.Id]));
            var responses = await Task.WhenAll(new[] { raceLeft, raceRight }.Select(file =>
                client.PostAsJsonAsync("/api/knowledge/sync", new { events = new[] { file }, attribution = new { kind = "agent" } })));
            foreach (var item in responses)
            {
                item.EnsureSuccessStatusCode();
                var snapshot = (await item.Content.ReadFromJsonAsync<SyncResult>())!;
                var leaves = KnowledgeEventReplay.Replay(snapshot.Events).Leaves;
                Assert.Equal(leaves.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key).Order(), snapshot.Conflicts.Order());
                item.Dispose();
            }
        }
        using var response = await client.PostAsJsonAsync("/api/knowledge/sync", new { events = Array.Empty<object>(), attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fork = (await response.Content.ReadFromJsonAsync<SyncResult>())!;
        Assert.Equal(93, fork.Events.Length);
        Assert.Contains(identity.Id, fork.Conflicts);
        using var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/knowledge/concepts/{identity.Id}")
        { Content = JsonContent.Create(new { markdown = "# Changed", title = "Changed", description = "", type = "guidance", lifecycle = "stable", attribution = new { kind = "agent" } }) };
        edit.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var rejected = await client.SendAsync(edit);
        Assert.True(rejected.StatusCode == HttpStatusCode.Conflict, await rejected.Content.ReadAsStringAsync());
        using var resolved = await client.PostAsJsonAsync("/api/knowledge/sync/resolve", new { chosenLeaf = left.Id, attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var joined = (await resolved.Content.ReadFromJsonAsync<SyncResult>())!;
        Assert.DoesNotContain(identity.Id, joined.Conflicts);
        Assert.Equal(94, joined.Events.Length);
        var resolution = KnowledgeEventCodec.Decode(joined.Events.Single(e => { var value = KnowledgeEventCodec.Decode(e); return value.Document.Id == identity.Id && value.Parents.Count == 2; }));
        Assert.Equal("Left", resolution.Document.Title);
        Assert.Equal(new[] { left.Id, right.Id }.Order(), resolution.Parents.Order());
        using var queue = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/knowledge/reviews/queue?pageSize=50"));
        var reviewed = Assert.Single(queue.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("reference").GetString() == "concept:test/fork");
        Assert.Equal(System.Text.Json.JsonValueKind.String, reviewed.GetProperty("lastReviewedAt").ValueKind);
    }

    private sealed record SyncResult(KnowledgeEventFile[] Events, Guid[] Conflicts, string[] SourcePaths, string Snapshot);
    private sealed record Identity(Guid Id);
    private sealed record Workspace(Guid Id, string Branch, DateTimeOffset? LastSynchronizedAt);
    private sealed record WorkspaceList(Workspace[] Items);
}
