using FerglieSoap.Models;

namespace FerglieSoap.Services;

public interface IMediaLibraryService
{
    Task<IReadOnlyList<string>> GetDeadAirTracksAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetJinglesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> GetShowTracksAsync(ScheduledShow show, CancellationToken cancellationToken);

    Task RescanAsync(CancellationToken cancellationToken);
}
