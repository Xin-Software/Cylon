using Cylon.Application.Auditing;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeCorpusTests
{
    [Fact]
    public async Task ImportAndRead_PreservesDocumentTextAndSkipsIdenticalReimports()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);

        var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new ImportKnowledgeCommand(context));
        Assert.True(imported.IsSuccess);
        Assert.Equal(0, imported.Value!.UnchangedDocuments);

        var read = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("concept:domain/work-item-versioning"));
        Assert.True(read.IsSuccess);
        Assert.Contains("The version changes once per unit of work.", read.Value!.Markdown);
        Assert.True(read.Value.IsComplete);

        var repeated = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new ImportKnowledgeCommand(context with { Now = context.Now.AddSeconds(1) }));
        Assert.True(repeated.IsSuccess);
        Assert.Equal(0, repeated.Value!.ImportedDocuments);
        Assert.Equal(0, repeated.Value.UpdatedDocuments);
        Assert.Equal(repeated.Value.UnchangedDocuments, imported.Value.ImportedDocuments);
    }

    [Fact]
    public async Task ListDocuments_UsesSnapshotBoundContinuation()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(new(context));

        var first = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new ListKnowledgeDocumentsQuery(PageSize: 1));
        Assert.True(first.IsSuccess);
        Assert.Single(first.Value!.Items);
        Assert.NotNull(first.Value.ContinuationToken);

        var second = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new ListKnowledgeDocumentsQuery(PageSize: 1, ContinuationToken: first.Value.ContinuationToken));
        Assert.True(second.IsSuccess);
        Assert.Single(second.Value!.Items);
        Assert.Equal(first.Value.Snapshot, second.Value.Snapshot);
        Assert.NotEqual(first.Value.Items[0].Reference, second.Value.Items[0].Reference);
    }

    private static ServiceProvider CreateProvider(string databasePath)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddApplicationFrameworkServices()
            .AddApplicationFrameworkMiddleware()
            .AddCommandHandlersFromAssembly(typeof(ImportKnowledgeHandler).Assembly)
            .AddQueryHandlersFromAssembly(typeof(GetKnowledgeDocumentHandler).Assembly)
            .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddScoped<IAfterCommitActions, AfterCommitActions>();
        services.AddSingleton(new KnowledgeCorpusOptions(
            Path.Combine(RepositoryRoot(), "knowledge")));
        services.AddSqlitePersistence(databasePath);
        return services.BuildServiceProvider();
    }

    private static string RepositoryRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
}
