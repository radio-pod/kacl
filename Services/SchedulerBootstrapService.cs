namespace FerglieSoap.Services;

public sealed class SchedulerBootstrapService(
    IShowSchedulerService showSchedulerService,
    ILogger<SchedulerBootstrapService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting scheduler bootstrap sync.");
        await showSchedulerService.SyncAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
