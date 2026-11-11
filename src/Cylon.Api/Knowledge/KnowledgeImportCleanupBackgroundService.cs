using Cylon.Application.Knowledge;

namespace Cylon.Api.Knowledge;

internal sealed class KnowledgeImportCleanupBackgroundService(
    IServiceScopeFactory scopeFactory, TimeProvider clock,
    ILogger<KnowledgeImportCleanupBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<KnowledgeImportCleanupProcessor>()
                    .ProcessAsync(stoppingToken);
                if (result.IsFailure)
                    logger.LogWarning("Knowledge import cleanup did not complete.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Knowledge import cleanup failed.");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
        }
    }
}
