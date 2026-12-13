using DurableTask.AzureStorage;
using DurableTask.Core;

namespace DtfTutorial;

public sealed class DurableTaskWorker(
    AzureStorageOrchestrationService storage,
    TaskHubWorker worker,
    ILogger<DurableTaskWorker> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await storage.CreateIfNotExistsAsync();
        await worker.StartAsync();
        logger.LogInformation("DTF worker started with Azure Storage persistence.");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping DTF worker.");
        await worker.StopAsync();
    }
}
