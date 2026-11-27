using System.Collections.Concurrent;
using Cylon.Application.Auditing;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkReviews;
using Cylon.Domain.Plans;
using Cylon.Application.WorkItems;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkReviews;
using Cylon.Application.WorkItemRetrospectives;
using Cylon.Application.Knowledge;
using Cylon.Application.Plans;
using Cylon.Infrastructure.Auditing;
using Cylon.Infrastructure.Knowledge;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using SqliteTransaction = Cylon.Infrastructure.Persistence.SqliteTransaction;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xin.Libs.Framework;

namespace Cylon.Infrastructure;

public static class ServiceCollectionExtensions
{
    private sealed record PersistenceTarget(string ConnectionString, bool IsWorkspace);

    public static IServiceCollection AddSqlitePersistence(this IServiceCollection services, string databasePath) =>
        RegisterPersistence(services, databasePath, null, null);

    public static IServiceCollection AddSqlitePersistence(this IServiceCollection services, string databasePath,
        Func<IServiceProvider, KnowledgeWorkspace?> selectWorkspace) =>
        RegisterPersistence(services, databasePath, selectWorkspace, null);

    public static IServiceCollection AddSqlitePersistence(this IServiceCollection services, string databasePath,
        Func<IServiceProvider, KnowledgeWorkspace?> selectWorkspace, Func<IServiceProvider, Guid> selectProject) =>
        RegisterPersistence(services, databasePath, selectWorkspace, selectProject);

    private static IServiceCollection RegisterPersistence(IServiceCollection services, string databasePath,
        Func<IServiceProvider, KnowledgeWorkspace?>? selectWorkspace, Func<IServiceProvider, Guid>? selectProject)
    {
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton(_ => new SqliteDatabase(databasePath, workspaceKnowledge: selectWorkspace != null));
        var projects = new ConcurrentDictionary<Guid, Lazy<SqliteDatabase>>();
        var routingSettings = new ConcurrentDictionary<Guid, Lazy<ModelRoutingSettingsStore>>();
        var fullDatabasePath = Path.GetFullPath(databasePath);
        string GetProjectDatabasePath(Guid id)
        {
            var directory = fullDatabasePath + ".projects";
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, $"{id:D}.sqlite");
        }

        services.AddScoped(provider =>
        {
            var projectId = selectProject?.Invoke(provider) ?? Guid.Empty;
            var timeProvider = provider.GetRequiredService<TimeProvider>();
            return routingSettings.GetOrAdd(projectId, id => new Lazy<ModelRoutingSettingsStore>(() =>
            {
                var path = id == Guid.Empty ? fullDatabasePath : GetProjectDatabasePath(id);
                // A routing write can hold a settings lock during a project work item transaction.
                return new ModelRoutingSettingsStore(path + ".model-routing.sqlite", timeProvider);
            })).Value;
        });
        services.AddScoped(provider =>
        {
            var workspace = selectWorkspace?.Invoke(provider);
            if (workspace == null)
            {
                var projectId = selectProject?.Invoke(provider) ?? Guid.Empty;
                if (projectId == Guid.Empty)
                    return new PersistenceTarget(provider.GetRequiredService<SqliteDatabase>().ConnectionString, false);
                var projectDatabase = projects.GetOrAdd(projectId, id => new Lazy<SqliteDatabase>(() =>
                    new SqliteDatabase(GetProjectDatabasePath(id), workspaceKnowledge: true))).Value;
                return new PersistenceTarget(projectDatabase.ConnectionString, false);
            }
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = workspace.DatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                ForeignKeys = true,
                Pooling = false,
                DefaultTimeout = 30
            };
            return new PersistenceTarget(connection.ToString(), true);
        });
        services.AddDbContext<SqlitePersistenceContext>((provider, options) =>
        {
            options.UseSqlite(provider.GetRequiredService<PersistenceTarget>().ConnectionString);
            options.AddInterceptors(provider.GetServices<IInterceptor>());
        });
        services.AddScoped<SqliteTransaction>();
        services.AddScoped<IUnitOfWork, SqliteUnitOfWork>();
        services.AddScoped<SqliteWorkItemStore>();
        services.AddScoped<IStore<WorkItem, WorkItemId>>(sp => sp.GetRequiredService<SqliteWorkItemStore>());
        services.AddScoped<IWorkItemHierarchyStore>(sp => sp.GetRequiredService<SqliteWorkItemStore>());
        services.AddScoped<IWorkItemReadStore, SqliteWorkItemReader>();
        services.AddScoped<IStore<WorkExecution, WorkExecutionId>, SqliteWorkExecutionStore>();
        services.AddScoped<IWorkExecutionReadStore, SqliteWorkExecutionReader>();
        services.AddScoped<IStore<WorkReview, WorkReviewId>, SqliteWorkReviewStore>();
        services.AddScoped<IWorkReviewReadStore, SqliteWorkReviewReader>();
        services.AddScoped<IWorkItemRetrospectiveStore, SqliteWorkItemRetrospectiveStore>();
        services.AddScoped<WorkItemRetrospectiveService>();
        services.AddScoped<IStore<Plan, PlanId>, SqlitePlanStore>();
        services.AddScoped<IPlanReadStore, SqlitePlanReader>();
        services.AddScoped<IStore<WorkActor, WorkActorId>, SqliteWorkActorStore>();
        services.AddScoped<IStore<AgentProfile, AgentProfileId>, SqliteAgentProfileStore>();
        services.AddScoped<IAuditLog, SqliteAuditLog>();
        services.AddScoped<IKnowledgeCorpusStore>(provider => new SqliteKnowledgeCorpusStore(
            provider.GetRequiredService<SqliteTransaction>(), provider.GetRequiredService<PersistenceTarget>().IsWorkspace));
        services.AddScoped<IKnowledgeReader, SqliteKnowledgeReader>();
        services.AddScoped<IKnowledgeReviewStore, SqliteKnowledgeReviewStore>();
        services.AddScoped<IKnowledgeIndexingJobStore, SqliteKnowledgeIndexingJobStore>();
        return services;
    }
}
