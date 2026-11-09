using Cylon.Application.Auditing;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Infrastructure.Auditing;
using Cylon.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSqlitePersistence(this IServiceCollection services, string databasePath)
    {
        services.AddSingleton(_ => new SqliteDatabase(databasePath));
        services.AddScoped<SqliteTransaction>();
        services.AddScoped<IUnitOfWork, SqliteUnitOfWork>();
        services.AddScoped<IStore<WorkItem, WorkItemId>, SqliteWorkItemStore>();
        services.AddScoped<IStore<WorkExecution, WorkExecutionId>, SqliteWorkExecutionStore>();
        services.AddScoped<IStore<WorkActor, WorkActorId>, SqliteWorkActorStore>();
        services.AddScoped<IStore<AgentProfile, AgentProfileId>, SqliteAgentProfileStore>();
        services.AddScoped<IAuditLog, SqliteAuditLog>();
        return services;
    }
}
