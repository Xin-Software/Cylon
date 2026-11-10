using Cylon.Application.Auditing;
using Cylon.Application.Knowledge;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Persistence;

public sealed class CallerAuditPersistenceTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(AttributionKind.Human, null)]
    [InlineData(AttributionKind.Agent, "  caller claims  ")]
    public async Task CallerEvents_CommitClaimsAndBusinessWritesTogether_AndRemainReadable(
        AttributionKind kind, string? label)
    {
        var caller = CallerAttribution.CreateCaller(kind, label).Value!;
        var context = MutationContext.ForCaller(caller, Now);
        var item = NewItem();
        var document = NewDocument();
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var result = await WriteAsync(scope.ServiceProvider, item, document, context);
            Assert.True(result.IsSuccess);
        }

        using var reopened = Provider();
        using var readScope = reopened.CreateScope();
        var services = readScope.ServiceProvider;
        Assert.True((await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).IsSuccess);
        Assert.NotNull((await services.GetRequiredService<IKnowledgeCorpusStore>()
            .LoadForMutationAsync(document.Id.Value)).Value);
        var entries = await services.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.Equal(2, entries.Count);
        Assert.Collection(entries,
            entry => Assert.Equal(item.Id.Value, entry.AggregateId),
            entry => Assert.Equal(document.Id.Value, entry.AggregateId));
        Assert.All(entries, entry =>
        {
            Assert.Null(entry.ActorId);
            Assert.Equal(caller, entry.Attribution);
            Assert.Equal(Now, entry.OccurredAtUtc);
            Assert.Equal(2, entry.SchemaVersion);
        });
        Assert.Equal([entries[1]], await services.GetRequiredService<IAuditLog>().ReadAsync(document.Id.Value));
    }

    [Theory]
    [InlineData("WorkItem")]
    [InlineData("KnowledgeDocument")]
    public async Task CallerAuditFailure_RollsBackWorkKnowledgeAndEarlierAuditWrites(string aggregateType)
    {
        var context = MutationContext.ForCaller(
            CallerAttribution.CreateCaller(AttributionKind.Agent, "copilot").Value!, Now);
        var item = NewItem();
        var document = NewDocument();
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TRIGGER reject_caller_audit BEFORE INSERT ON audit_entries
                WHEN NEW.aggregate_type = '{aggregateType}'
                BEGIN SELECT RAISE(ABORT, 'Injected audit failure'); END;
                """;
            command.ExecuteNonQuery();

            await Assert.ThrowsAsync<SqliteException>(() =>
                WriteAsync(scope.ServiceProvider, item, document, context));
        }

        using var reopened = Provider();
        using var readScope = reopened.CreateScope();
        var services = readScope.ServiceProvider;
        Assert.True((await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).IsFailure);
        Assert.Null((await services.GetRequiredService<IKnowledgeCorpusStore>()
            .LoadForMutationAsync(document.Id.Value)).Value);
        Assert.Empty(await services.GetRequiredService<IAuditLog>().ReadAllAsync());
        using var verify = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        verify.Open();
        using var count = verify.CreateCommand();
        count.CommandText = """
            SELECT (SELECT COUNT(*) FROM knowledge_revisions)
                 + (SELECT COUNT(*) FROM knowledge_changes)
                 + (SELECT COUNT(*) FROM knowledge_indexing_jobs);
            """;
        Assert.Equal(0L, count.ExecuteScalar());
    }

    private static Task<Result<Unit>> WriteAsync(
        IServiceProvider services, WorkItem item, KnowledgeDocument document, MutationContext context) =>
        services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            Assert.True(services.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(item).IsSuccess);
            // Knowledge business snapshots remain legacy until D8 and P5.
            Assert.True((await services.GetRequiredService<IKnowledgeCorpusStore>()
                .CreateAsync(document, "legacy-storage-actor", ct)).IsSuccess);
            var handler = new AuditEventHandler(services.GetRequiredService<IAuditLog>());
            var workAudit = await handler.HandleAsync(
                new WorkItemCreated(item, context), ct);
            if (workAudit.IsFailure)
                return workAudit;
            return await handler.HandleAsync(
                new KnowledgeDocumentCreated(document, context), ct);
        });

    private ServiceProvider Provider() => new ServiceCollection()
        .AddApplicationFrameworkServices()
        .AddSingleton(new KnowledgeCorpusOptions(AppContext.BaseDirectory))
        .AddSqlitePersistence(_database.Path)
        .BuildServiceProvider();

    private static WorkItem NewItem() => WorkItem.New(
        new WorkItemId(Guid.NewGuid()), null, "Audit item", "Description", 1,
        WorkItemStatus.Backlog, WorkItemKind.General, [], [], Now, null, null, 0).Value!;

    private static KnowledgeDocument NewDocument() => KnowledgeDocument.New(
        new KnowledgeDocumentId(Guid.NewGuid()), KnowledgeReference.Concept("audit-test").Value!,
        KnowledgeDocumentKind.Concept, "# Audit", null, "note", KnowledgeDocumentLifecycle.Stable,
        1, Now, null).Value!;
}
