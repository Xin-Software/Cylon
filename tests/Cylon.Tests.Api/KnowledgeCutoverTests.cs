using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cylon.Api.Knowledge;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class KnowledgeCutoverTests
{
    [Fact]
    public async Task RequestsAndIndexerUseIndependentWorkspaceScopes()
    {
        using var factory = new ApiFactory();
        factory.Git("-c", "user.name=Test", "-c", "user.email=test@localhost", "commit", "--allow-empty", "-qm", "Root");
        var linkedRoot = Path.Combine(factory.WorkspaceRoot, "linked");
        factory.Git("worktree", "add", "-qb", "feature", linkedRoot);
        var linked = factory.Registry.Register(linkedRoot);
        var staleRoot = Path.Combine(factory.WorkspaceRoot, "removed");
        factory.Git("worktree", "add", "-qb", "removed", staleRoot);
        factory.Registry.Register(staleRoot);
        factory.Git("worktree", "remove", staleRoot);

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<IKnowledgeEmbeddingService, FixedEmbeddings>()));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "http://localhost");
        foreach (var workspace in new[] { factory.MainWorkspace, linked })
        {
            client.DefaultRequestHeaders.Remove(KnowledgeWorkspaceIdentity.Header);
            client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, workspace.Id.ToString());
            using var created = await client.PostAsJsonAsync("/api/knowledge/concepts", new
            {
                reference = "concept:shared-name", markdown = workspace.Branch, title = workspace.Branch, description = "",
                type = "guidance", lifecycle = "stable", attribution = new { kind = "agent" }
            });
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var worker = ActivatorUtilities.CreateInstance<KnowledgeIndexingBackgroundService>(host.Services);
        Assert.True(await worker.ProcessWorkspaces(default));
        Assert.False(await worker.ProcessWorkspaces(default));
        foreach (var workspace in new[] { factory.MainWorkspace, linked })
        {
            client.DefaultRequestHeaders.Remove(KnowledgeWorkspaceIdentity.Header);
            client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, workspace.Id.ToString());
            using var doc = await client.GetFromJsonAsync<JsonDocument>(
                "/api/knowledge/documents/by-reference?reference=concept%3Ashared-name");
            Assert.Equal(workspace.Branch, doc!.RootElement.GetProperty("markdown").GetString());
            using var db = new SqliteConnection($"Data Source={workspace.DatabasePath};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT vector FROM knowledge_embeddings";
            Assert.Equal(workspace.Branch == "main" ? 1f : 2f, BitConverter.ToSingle((byte[])cmd.ExecuteScalar()!));
        }
        using var plan = await client.PostAsJsonAsync("/api/plans", new
            { title = "Shared plan", body = "Scope", attribution = new { kind = "agent" } });
        Assert.Equal(HttpStatusCode.Created, plan.StatusCode);
        client.DefaultRequestHeaders.Remove(KnowledgeWorkspaceIdentity.Header);
        var plans = await client.GetStringAsync("/api/plans");
        Assert.Contains("Shared plan", plans);
    }

    [Fact]
    public async Task PopulatedLegacyDatabaseRequiresExplicitCutover()
    {
        using var factory = new ApiFactory();
        SqliteDatabaseInitializer.Initialize(factory.DatabasePath);
        using (var db = new SqliteConnection($"Data Source={factory.DatabasePath};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO knowledge_documents VALUES ('old','concept:old','Concept','body','Old','','Stable',1,
                    '2026-01-01',NULL,'hash','concept','pending')
                """;
            cmd.ExecuteNonQuery();
        }
        using var client = factory.CreateClient();
        using var read = await client.GetAsync("/api/knowledge/documents");
        Assert.Equal(HttpStatusCode.Conflict, read.StatusCode);
        Assert.Contains("knowledge_cutover_required", await read.Content.ReadAsStringAsync());
        Assert.False(File.Exists(factory.MainWorkspace.DatabasePath));
        using var plans = await client.GetAsync("/api/plans");
        Assert.Equal(HttpStatusCode.OK, plans.StatusCode);
    }

    private sealed class FixedEmbeddings : IKnowledgeEmbeddingService
    {
        public string Model => "test";
        public Task<Result<float[]>> EmbedAsync(string text, KnowledgeEmbeddingPurpose purpose, CancellationToken cancellationToken)
            => Task.FromResult(new float[] { text.Contains("main", StringComparison.Ordinal) ? 1f : 2f }.ToResult());
    }
}
