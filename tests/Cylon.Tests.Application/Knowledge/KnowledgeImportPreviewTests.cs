using Cylon.Application.Auditing;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeImportPreviewTests
{
    [Fact]
    public async Task Preview_IsDurableIdempotentAndDoesNotMutateTheCorpus()
    {
        using var database = new SqliteTestDatabase();
        var id = Guid.NewGuid();
        KnowledgeImportPreview preview;
        using (var provider = Provider(database.Path))
        {
            preview = await Preview(provider, id, new KnowledgeBundleDocument("a.md", "# Exact\n[missing](missing.md)"));
            Assert.Equal("previewed", preview.Status);
            Assert.Equal("new", Assert.Single(preview.Documents).Disposition);
            Assert.Single(preview.Warnings);
            foreach (var table in new[] { "knowledge_documents", "knowledge_revisions", "knowledge_edges",
                "knowledge_documents_fts", "knowledge_indexing_jobs", "knowledge_changes", "audit_entries" })
                Assert.Equal(0L, Scalar(database.Path, $"SELECT COUNT(*) FROM {table}"));
            Assert.Equal(TimeSpan.FromHours(24), preview.ExpiresAt - preview.CreatedAt);
            var repeated = await Preview(provider, id, new KnowledgeBundleDocument("a.md", "# Exact\n[missing](missing.md)"));
            Assert.Equal(preview, repeated with { Documents = preview.Documents, Warnings = preview.Warnings });
            using var scope = provider.CreateScope();
            var conflict = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                .SendAsync<PreviewKnowledgeImportCommand, KnowledgeImportPreview>(
                    new(new(id, "knowledge", [new("a.md", "# Different")]), Context()));
            Assert.True(conflict.IsFailure);
        }
        using (var restarted = Provider(database.Path))
        {
            var read = await Read(restarted, id);
            Assert.Equal(preview.Fingerprint, read.Fingerprint);
            Assert.Equal("previewed", read.Status);
        }
    }

    [Fact]
    public async Task Expiry_DeletesCapturedContentAndRetainsIdentityAndOutcomes()
    {
        using var database = new SqliteTestDatabase();
        var clock = new TestClock();
        using var provider = Provider(database.Path, clock: clock);
        var id = Guid.NewGuid();
        var preview = await Preview(provider, id, new KnowledgeBundleDocument("a.md", "# Captured"));
        clock.Now = preview.ExpiresAt;
        var expired = await Read(provider, id);
        Assert.Equal("expired", expired.Status);
        Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews"));
        var retry = await Preview(provider, id, new KnowledgeBundleDocument("a.md", "# Captured"));
        Assert.Equal("expired", retry.Status);
    }

    [Fact]
    public async Task Capacity_IsAtomicAcrossConcurrentSubmissionsAndExpiresOldPayloads()
    {
        using var database = new SqliteTestDatabase();
        var clock = new TestClock();
        using var provider = Provider(database.Path, new() { MaxPendingBytes = 10 }, clock);
        async Task<Result<KnowledgeImportPreview>> Submit(Guid id)
        {
            using var scope = provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                .SendAsync<PreviewKnowledgeImportCommand, KnowledgeImportPreview>(
                    new(new(id, "knowledge", [new("a.md", "1234567890")]), Context()));
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => Submit(Guid.NewGuid()))));
        Assert.Single(results, item => item.IsSuccess);
        Assert.Equal(3, results.Count(item => item.Error is KnowledgeImportCapacityError));
        clock.Now = clock.Now.AddHours(25);
        Assert.True((await Submit(Guid.NewGuid())).IsSuccess);
        Assert.Equal(1L, Scalar(database.Path,
            "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL"));
    }

    [Fact]
    public async Task Cleanup_ExpiresUnusedPreviewsWithoutAnotherImportRequest()
    {
        using var database = new SqliteTestDatabase();
        var clock = new TestClock();
        using var provider = Provider(database.Path, new() { PreviewLifetime = TimeSpan.FromMinutes(2) }, clock);
        await Preview(provider, Guid.NewGuid(), new KnowledgeBundleDocument("a.md", "# Captured"));
        clock.Now = clock.Now.AddMinutes(2);
        using var scope = provider.CreateScope();
        var cleanup = await scope.ServiceProvider.GetRequiredService<KnowledgeImportCleanupProcessor>()
            .ProcessAsync();
        Assert.True(cleanup.IsSuccess, cleanup.Error?.ToString());
        Assert.Equal(0L, Scalar(database.Path,
            "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews"));
    }

    [Fact]
    public async Task ConcurrentIdenticalSubmissions_ClaimOneDurableIdentity()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var id = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => Preview(provider, id, new KnowledgeBundleDocument("a.md", "# Same")))));
        Assert.All(results, preview =>
        {
            Assert.Equal(results[0].CreatedAt, preview.CreatedAt);
            Assert.Equal(results[0].Fingerprint, preview.Fingerprint);
        });
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_provenance"));
    }

    internal static ServiceProvider Provider(string path, KnowledgeImportOptions? options = null, TestClock? clock = null,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationFrameworkServices().AddApplicationFrameworkMiddleware()
            .AddCommandHandlersFromAssembly(typeof(PreviewKnowledgeImportHandler).Assembly)
            .AddQueryHandlersFromAssembly(typeof(GetKnowledgeDocumentHandler).Assembly)
            .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddScoped<IAfterCommitActions, AfterCommitActions>();
        services.AddSingleton(new KnowledgeCorpusOptions("absent-knowledge"));
        services.AddSingleton(options ?? new());
        services.AddSingleton<TimeProvider>(clock ?? new TestClock());
        services.AddSqlitePersistence(path);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    internal static MutationContext Context() => new(Guid.NewGuid(), DateTimeOffset.UtcNow);

    internal static async Task<KnowledgeImportPreview> Preview(ServiceProvider provider, Guid id,
        params KnowledgeBundleDocument[] documents)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<PreviewKnowledgeImportCommand, KnowledgeImportPreview>(
                new(new(id, "knowledge", documents), Context()));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    internal static async Task<KnowledgeImportPreview> Read(ServiceProvider provider, Guid id)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<GetKnowledgeImportCommand, KnowledgeImportPreview>(new(id));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    internal static long Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    internal sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
