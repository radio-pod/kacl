using FerglieSoap.Services;
using Quartz;

namespace FerglieSoap.Jobs;

public sealed class StartShowJob(
    IPlayoutCoordinator playoutCoordinator,
    ILogger<StartShowJob> logger) : IJob
{
    public const string ShowIdDataKey = "showId";

    public async Task Execute(IJobExecutionContext context)
    {
        var showIdValue = context.MergedJobDataMap.GetString(ShowIdDataKey);
        if (!Guid.TryParse(showIdValue, out var showId))
        {
            logger.LogError("Quartz trigger fired with invalid show id value: {ShowIdValue}", showIdValue);
            return;
        }

        var started = await playoutCoordinator.StartShowAsync(showId, "Quartz schedule trigger", context.CancellationToken);
        if (!started)
        {
            logger.LogWarning("Quartz trigger fired for show {ShowId}, but it could not be started.", showId);
        }
    }
}
