using Cylon.Application.Knowledge;
using Cylon.Infrastructure.Knowledge;

namespace Cylon.Api.Knowledge;

internal sealed class KnowledgeIndexingBackgroundService(
    IServiceScopeFactory scopeFactory,
    KnowledgeWorkspaceRegistry registry,
    KnowledgeWorkspaceAccess access,
    IServiceProvider services,
    ILogger<KnowledgeIndexingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if ((services.GetService<CentralKnowledgeWorkspaces>() == null && access.NeedsCutover()) || !await ProcessWorkspaces(stoppingToken))
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Knowledge indexing failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    internal async Task<bool> ProcessWorkspaces(CancellationToken cancellationToken)
    {
        var progressed = false;
        var central = services.GetService<CentralKnowledgeWorkspaces>();
        var ids = central != null
            ? central.ListAll().Select(item => (item.Id, Workspace: (KnowledgeWorkspace?)item.AsWorkspace()))
            : registry.RegisteredIds().Select(id => (Id: id, Workspace: (KnowledgeWorkspace?)null));
        foreach (var (id, stored) in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var workspace = stored ?? registry.Resolve(id);
                if (workspace == null || !File.Exists(workspace.DatabasePath)) continue;
                using var scope = scopeFactory.CreateScope();
                scope.ServiceProvider.GetRequiredService<KnowledgeWorkspaceSelection>().Workspace = workspace;
                var processor = scope.ServiceProvider.GetRequiredService<KnowledgeIndexingProcessor>();
                var result = await processor.ProcessNextAsync(cancellationToken);
                if (result.IsFailure)
                    logger.LogWarning("Indexing a job failed in workspace {WorkspaceId}.", id);
                else
                    progressed |= result.Value;
            }
            catch (WorkspaceBranchException)
            {
                // Removed or switched worktrees keep their local queue until they become eligible again.
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Indexing failed in workspace {WorkspaceId}.", id);
            }
        }
        return progressed;
    }
}
