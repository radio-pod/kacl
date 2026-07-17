using FerglieSoap.Common;
using FerglieSoap.Models;
using FerglieSoap.Options;
using Microsoft.Extensions.Options;

namespace FerglieSoap.Services;

public sealed class MediaLibraryService(
    IHostEnvironment hostEnvironment,
    IOptionsMonitor<AutomationOptions> optionsMonitor,
    ILogger<MediaLibraryService> logger) : IMediaLibraryService
{
    private static readonly HashSet<string> SupportedExtensions =
    [
        ".mp3",
        ".aac",
        ".m4a",
        ".ogg",
        ".wav",
        ".flac"
    ];

    public Task<IReadOnlyList<string>> GetDeadAirTracksAsync(CancellationToken cancellationToken)
    {
        var folder = PathResolver.Resolve(hostEnvironment.ContentRootPath, optionsMonitor.CurrentValue.DeadAirFolder);
        return Task.FromResult<IReadOnlyList<string>>(ScanDirectory(folder));
    }

    public Task<IReadOnlyList<string>> GetJinglesAsync(CancellationToken cancellationToken)
    {
        var folder = PathResolver.Resolve(hostEnvironment.ContentRootPath, optionsMonitor.CurrentValue.JingleFolder);
        return Task.FromResult<IReadOnlyList<string>>(ScanDirectory(folder));
    }

    public Task<IReadOnlyList<string>> GetShowTracksAsync(ScheduledShow show, CancellationToken cancellationToken)
    {
        var path = PathResolver.Resolve(hostEnvironment.ContentRootPath, show.PlaylistPath);

        if (Directory.Exists(path))
        {
            return Task.FromResult<IReadOnlyList<string>>(ScanDirectory(path));
        }

        if (!File.Exists(path))
        {
            logger.LogWarning("Show path does not exist: {Path}", path);
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        var extension = Path.GetExtension(path);
        if (extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            var tracks = ParsePlaylist(path);
            return Task.FromResult<IReadOnlyList<string>>(tracks);
        }

        if (IsAudioFile(path))
        {
            return Task.FromResult<IReadOnlyList<string>>([path]);
        }

        logger.LogWarning("Show path was not a supported audio file or playlist: {Path}", path);
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public Task RescanAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Media library rescan requested.");
        return Task.CompletedTask;
    }

    private static IReadOnlyList<string> ScanDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return Array.Empty<string>();
        }

        return Directory
            .EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
            .Where(IsAudioFile)
            .OrderBy(static x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<string> ParsePlaylist(string playlistPath)
    {
        var playlistDirectory = Path.GetDirectoryName(playlistPath) ?? Directory.GetCurrentDirectory();
        var files = new List<string>();

        foreach (var line in File.ReadLines(playlistPath))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            var candidate = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(playlistDirectory, trimmed));

            if (File.Exists(candidate) && IsAudioFile(candidate))
            {
                files.Add(candidate);
            }
        }

        return files
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsAudioFile(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path));
}
