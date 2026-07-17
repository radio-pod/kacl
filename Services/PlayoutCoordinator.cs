using FerglieSoap.Data;
using FerglieSoap.Models;
using FerglieSoap.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FerglieSoap.Services;

public sealed class PlayoutCoordinator(
    IServiceScopeFactory scopeFactory,
    IMediaLibraryService mediaLibrary,
    IAudioProbeService audioProbeService,
    IOptionsMonitor<AutomationOptions> optionsMonitor,
    ILogger<PlayoutCoordinator> logger) : IPlayoutCoordinator
{
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _interruptSignal = new(0, int.MaxValue);
    private readonly Dictionary<Guid, int> _showTrackIndex = new();
    private readonly Random _random = new();

    private ActiveShowRuntime? _activeShow;
    private PlayoutTrack? _currentTrack;
    private int _tracksSinceLastJingle;
    private long _trackSequence;

    public async Task<bool> StartShowAsync(Guid showId, string reason, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
        var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(x => x.Id == showId, cancellationToken);
        if (show is null || !show.Enabled)
        {
            return false;
        }

        var endUtc = ResolveShowEnd(show);
        lock (_stateLock)
        {
            _activeShow = new ActiveShowRuntime(show.Id, show.Name, show.PlaylistPath, show.Priority, endUtc);
            if (!_showTrackIndex.ContainsKey(show.Id))
            {
                _showTrackIndex[show.Id] = 0;
            }
        }

        logger.LogInformation(
            "Show {ShowId} ({ShowName}) started. Reason: {Reason}. Ends at {EndUtc}",
            show.Id,
            show.Name,
            reason,
            endUtc);
        SignalInterrupt();
        return true;
    }

    public Task<bool> StopShowAsync(Guid showId, string reason, CancellationToken cancellationToken)
    {
        var stopped = false;
        lock (_stateLock)
        {
            if (_activeShow?.ShowId == showId)
            {
                _activeShow = null;
                _showTrackIndex.Remove(showId);
                stopped = true;
            }
        }

        if (stopped)
        {
            logger.LogInformation("Show {ShowId} stopped. Reason: {Reason}", showId, reason);
            SignalInterrupt();
        }

        return Task.FromResult(stopped);
    }

    public Task<bool> StopActiveShowAsync(string reason, CancellationToken cancellationToken)
    {
        Guid? showId = null;
        lock (_stateLock)
        {
            if (_activeShow is not null)
            {
                showId = _activeShow.ShowId;
                _activeShow = null;
            }
        }

        if (!showId.HasValue)
        {
            return Task.FromResult(false);
        }

        _showTrackIndex.Remove(showId.Value);
        logger.LogInformation("Active show {ShowId} stopped. Reason: {Reason}", showId.Value, reason);
        SignalInterrupt();
        return Task.FromResult(true);
    }

    public Task SkipCurrentTrackAsync(string reason, CancellationToken cancellationToken)
    {
        logger.LogInformation("Track skip requested. Reason: {Reason}", reason);
        SignalInterrupt();
        return Task.CompletedTask;
    }

    public async Task<PlayoutTrack?> SelectNextTrackAsync(CancellationToken cancellationToken)
    {
        ExpireActiveShowIfNeeded();

        var options = optionsMonitor.CurrentValue;

        ActiveShowRuntime? activeShow;
        var tracksSinceLastJingle = 0;
        var shouldPlayJingle = false;
        lock (_stateLock)
        {
            activeShow = _activeShow;
            tracksSinceLastJingle = _tracksSinceLastJingle;
            shouldPlayJingle = options.JingleEveryTracks > 0 && tracksSinceLastJingle >= options.JingleEveryTracks;
        }

        TrackCandidate? candidate = null;

        if (shouldPlayJingle)
        {
            var jingles = await mediaLibrary.GetJinglesAsync(cancellationToken);
            if (jingles.Count > 0)
            {
                candidate = new TrackCandidate(PickRandom(jingles), "jingle", null, null);
            }
        }

        if (candidate is null && activeShow is not null)
        {
            var showTracks = await mediaLibrary.GetShowTracksAsync(
                new ScheduledShow { PlaylistPath = activeShow.PlaylistPath },
                cancellationToken);

            if (showTracks.Count > 0)
            {
                var track = SelectNextShowTrack(activeShow.ShowId, showTracks);
                candidate = new TrackCandidate(track, "show", activeShow.ShowId, activeShow.ShowName);
            }
            else
            {
                logger.LogWarning(
                    "Active show {ShowId} has no playable audio in path {PlaylistPath}",
                    activeShow.ShowId,
                    activeShow.PlaylistPath);
            }
        }

        if (candidate is null)
        {
            var deadAirTracks = await mediaLibrary.GetDeadAirTracksAsync(cancellationToken);
            if (deadAirTracks.Count > 0)
            {
                candidate = new TrackCandidate(PickRandom(deadAirTracks), "dead-air", null, null);
            }
        }

        if (candidate is null)
        {
            lock (_stateLock)
            {
                if (_currentTrack is not null)
                {
                    _currentTrack = null;
                    _trackSequence++;
                }
            }

            return null;
        }

        var duration = await audioProbeService.GetDurationAsync(candidate.TrackPath, cancellationToken);
        if (duration <= TimeSpan.Zero)
        {
            duration = TimeSpan.FromSeconds(Math.Max(1, options.DefaultTrackDurationSeconds));
        }

        var now = DateTimeOffset.UtcNow;
        var nextTrack = new PlayoutTrack(
            candidate.TrackPath,
            candidate.Source,
            candidate.ShowId,
            candidate.ShowName,
            now,
            duration);

        lock (_stateLock)
        {
            _currentTrack = nextTrack;
            _trackSequence++;
            _tracksSinceLastJingle = nextTrack.Source.Equals("jingle", StringComparison.OrdinalIgnoreCase)
                ? 0
                : _tracksSinceLastJingle + 1;
        }

        return nextTrack;
    }

    public TimeSpan GetTrackWindow(PlayoutTrack track)
    {
        if (!track.Source.Equals("show", StringComparison.OrdinalIgnoreCase) || track.ShowId is null)
        {
            return track.Duration;
        }

        lock (_stateLock)
        {
            if (_activeShow?.ShowId != track.ShowId)
            {
                return TimeSpan.Zero;
            }

            var remaining = _activeShow.EndsUtc - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            return remaining < track.Duration ? remaining : track.Duration;
        }
    }

    public async Task<bool> WaitForInterruptAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration <= TimeSpan.Zero)
        {
            return false;
        }

        while (_interruptSignal.CurrentCount > 0)
        {
            _interruptSignal.Wait(0);
        }

        using var timeout = new CancellationTokenSource(duration);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            await _interruptSignal.WaitAsync(linked.Token);
            return true;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return false;
        }
    }

    public PlayoutSnapshot GetSnapshot()
    {
        ExpireActiveShowIfNeeded();

        lock (_stateLock)
        {
            return new PlayoutSnapshot(
                _activeShow?.ShowId,
                _activeShow?.ShowName,
                _activeShow?.EndsUtc,
                _currentTrack?.Source,
                _currentTrack?.FilePath,
                _currentTrack?.ShowName,
                _currentTrack?.StartedUtc,
                _currentTrack?.Duration,
                _tracksSinceLastJingle,
                _trackSequence);
        }
    }

    private string SelectNextShowTrack(Guid showId, IReadOnlyList<string> tracks)
    {
        lock (_stateLock)
        {
            var index = _showTrackIndex.TryGetValue(showId, out var existingIndex) ? existingIndex : 0;
            var selected = tracks[index % tracks.Count];
            _showTrackIndex[showId] = (index + 1) % tracks.Count;
            return selected;
        }
    }

    private string PickRandom(IReadOnlyList<string> files)
    {
        lock (_random)
        {
            return files[_random.Next(files.Count)];
        }
    }

    private void ExpireActiveShowIfNeeded()
    {
        ActiveShowRuntime? expiredShow = null;
        lock (_stateLock)
        {
            if (_activeShow is not null && _activeShow.EndsUtc <= DateTimeOffset.UtcNow)
            {
                expiredShow = _activeShow;
                _activeShow = null;
                _showTrackIndex.Remove(expiredShow.ShowId);
            }
        }

        if (expiredShow is not null)
        {
            logger.LogInformation(
                "Show {ShowId} ({ShowName}) expired at {EndUtc}",
                expiredShow.ShowId,
                expiredShow.ShowName,
                expiredShow.EndsUtc);
            SignalInterrupt();
        }
    }

    private DateTimeOffset ResolveShowEnd(ScheduledShow show)
    {
        if (!string.IsNullOrWhiteSpace(show.CronExpression))
        {
            return DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, show.DurationMinutes));
        }

        if (show.OneOffEndUtc.HasValue)
        {
            return show.OneOffEndUtc.Value.ToUniversalTime();
        }

        return DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, show.DurationMinutes));
    }

    private void SignalInterrupt()
    {
        try
        {
            _interruptSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            logger.LogDebug("Interrupt signal semaphore was already full.");
        }
    }

    private sealed record ActiveShowRuntime(
        Guid ShowId,
        string ShowName,
        string PlaylistPath,
        int Priority,
        DateTimeOffset EndsUtc);

    private sealed record TrackCandidate(
        string TrackPath,
        string Source,
        Guid? ShowId,
        string? ShowName);
}
