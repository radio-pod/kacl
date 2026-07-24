using KACL.Models;

namespace KACL.Services;

public interface IPlayoutCoordinator {
  Task<ExternalPlayoutStartResult> StartExternalSessionAsync(
    ExternalPlayoutStartRequest request,
    string contentRootPath,
    CancellationToken cancellationToken);

  Task<bool> StartShowAsync(Guid showId, string reason, CancellationToken cancellationToken);

  Task<bool> StopShowAsync(Guid showId, string reason, CancellationToken cancellationToken);

  Task<bool> StopActiveShowAsync(string reason, CancellationToken cancellationToken);

  Task SkipCurrentTrackAsync(string reason, CancellationToken cancellationToken);

  Task<PlayoutTrack?> SelectNextTrackAsync(CancellationToken cancellationToken);

  TimeSpan GetTrackWindow(PlayoutTrack track);

  Task<bool> WaitForInterruptAsync(TimeSpan duration, CancellationToken cancellationToken);

  PlayoutSnapshot GetSnapshot();
}
