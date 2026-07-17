using FerglieSoap.Models;

namespace FerglieSoap.Services;

public sealed class PlayoutWorker(
    IPlayoutCoordinator playoutCoordinator,
    ILogger<PlayoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Playout worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var nextTrack = await playoutCoordinator.SelectNextTrackAsync(stoppingToken);
            if (nextTrack is null)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                continue;
            }

            LogTrackStart(nextTrack);
            var waitWindow = playoutCoordinator.GetTrackWindow(nextTrack);
            if (waitWindow <= TimeSpan.Zero)
            {
                await playoutCoordinator.SkipCurrentTrackAsync("Track window elapsed immediately.", stoppingToken);
                continue;
            }

            await playoutCoordinator.WaitForInterruptAsync(waitWindow, stoppingToken);
        }

        logger.LogInformation("Playout worker stopped.");
    }

    private void LogTrackStart(PlayoutTrack track)
    {
        logger.LogInformation(
            "Now playing source={Source} show={ShowName} track={TrackPath} duration={DurationSeconds}s",
            track.Source,
            track.ShowName ?? "none",
            track.FilePath,
            Math.Round(track.Duration.TotalSeconds, 2));
    }
}
