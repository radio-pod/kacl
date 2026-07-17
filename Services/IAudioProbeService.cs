namespace FerglieSoap.Services;

public interface IAudioProbeService
{
    Task<TimeSpan> GetDurationAsync(string filePath, CancellationToken cancellationToken);
}
