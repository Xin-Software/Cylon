using Cylon.Application.Knowledge;

namespace Cylon.Api.Knowledge;

internal sealed class KnowledgeIndexingBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<KnowledgeIndexingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<KnowledgeIndexingProcessor>();
                var result = await processor.ProcessNextAsync(stoppingToken);
                if (result.IsFailure)
                {
                    logger.LogWarning("Knowledge indexing did not complete. The job remains visible for retry.");
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
                else if (result.Value is false)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Knowledge indexing failed unexpectedly.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
