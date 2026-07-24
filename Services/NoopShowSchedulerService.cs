namespace KACL.Services;

public sealed class NoopShowSchedulerService : IShowSchedulerService {
  public Task SyncAsync(CancellationToken cancellationToken) {
    return Task.CompletedTask;
  }
}
