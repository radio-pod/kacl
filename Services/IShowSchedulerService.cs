namespace KACL.Services;

public interface IShowSchedulerService {
  Task SyncAsync(CancellationToken cancellationToken);
}
