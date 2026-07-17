namespace FerglieSoap.Services;

public interface IShowSchedulerService
{
    Task SyncAsync(CancellationToken cancellationToken);
}
