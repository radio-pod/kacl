using KACL.Common;
using KACL.Data;
using KACL.Models;
using KACL.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KACL.Services;

public sealed class PlayoutCoordinator(
  IServiceScopeFactory scopeFactory,
  IMediaLibraryService mediaLibrary,
  IAudioProbeService audioProbeService,
  IPlayoutEventPublisher eventPublisher,
  IOptionsMonitor<AutomationOptions> optionsMonitor,
  ILogger<PlayoutCoordinator> logger) : IPlayoutCoordinator {
  private readonly SemaphoreSlim _interruptSignal = new(0, int.MaxValue);
  private readonly Random _random = new();
  private readonly Dictionary<string, int> _sessionTrackIndex = new();
  private readonly object _stateLock = new();

  private ActiveShowRuntime? _activeSession;
  private PlayoutTrack? _currentTrack;
  private PlayoutTrack? _reportedTrack;
  private long _trackSequence;
  private int _tracksSinceLastJingle;

  public async Task<ExternalPlayoutStartResult> StartExternalSessionAsync(
    ExternalPlayoutStartRequest request,
    string contentRootPath,
    CancellationToken cancellationToken) {
    var resolvedPath = PathResolver.Resolve(contentRootPath, request.SourcePath);
    if (!File.Exists(resolvedPath) && !Directory.Exists(resolvedPath)) {
      return new ExternalPlayoutStartResult(false, $"SourcePath '{resolvedPath}' does not exist.", string.Empty, null);
    }

    var endsAtUtc = request.ExpectedEndsAtUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow.AddHours(1);
    if (endsAtUtc <= DateTimeOffset.UtcNow) {
      return new ExternalPlayoutStartResult(false, "ExpectedEndsAtUtc must be in the future.", string.Empty, null);
    }

    var normalizedSessionId = string.IsNullOrWhiteSpace(request.ExternalSessionId)
      ? $"external:{Guid.NewGuid():N}"
      : request.ExternalSessionId.Trim();

    var nextSession = new ActiveShowRuntime(
      ShowId: null,
      SessionId: normalizedSessionId,
      ShowName: request.Title.Trim(),
      PlaylistPath: resolvedPath,
      Artist: string.IsNullOrWhiteSpace(request.Artist) ? null : request.Artist.Trim(),
      ImageUrl: request.ImageUrl,
      Priority: int.MaxValue,
      EndsUtc: endsAtUtc,
      Metadata: request.Metadata);

    ReplaceActiveSession(nextSession, out var previousSession);

    if (previousSession is not null) {
      await PublishSessionStoppedAsync(previousSession, "Replaced by control API start request.", cancellationToken);
    }

    logger.LogInformation(
      "External session {SessionId} started with source {SourcePath}; ends at {EndsAtUtc}",
      nextSession.SessionId,
      nextSession.PlaylistPath,
      nextSession.EndsUtc);

    await PublishSessionStartedAsync(nextSession, "external", cancellationToken);
    SignalInterrupt();

    return new ExternalPlayoutStartResult(
      true,
      "Session started.",
      nextSession.SessionId,
      nextSession.EndsUtc);
  }

  public async Task<bool> StartShowAsync(Guid showId, string reason, CancellationToken cancellationToken) {
    using var scope = scopeFactory.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AutomationDbContext>();
    var show = await db.Shows.AsNoTracking().SingleOrDefaultAsync(x => x.Id == showId, cancellationToken);
    if (show is null || !show.Enabled) {
      return false;
    }

    var endUtc = ResolveShowEnd(show);
    var session = new ActiveShowRuntime(
      ShowId: show.Id,
      SessionId: $"show:{show.Id:N}",
      ShowName: show.Name,
      PlaylistPath: show.PlaylistPath,
      Artist: null,
      ImageUrl: null,
      Priority: show.Priority,
      EndsUtc: endUtc,
      Metadata: new Dictionary<string, string> {
        ["scheduledShowId"] = show.Id.ToString(),
      });

    ReplaceActiveSession(session, out var previousSession);

    if (previousSession is not null) {
      await PublishSessionStoppedAsync(previousSession, "Replaced by scheduled show start.", cancellationToken);
    }

    logger.LogInformation(
      "Show {ShowId} ({ShowName}) started. Reason: {Reason}. Ends at {EndUtc}",
      show.Id,
      show.Name,
      reason,
      endUtc);

    await PublishSessionStartedAsync(session, "scheduled", cancellationToken);
    SignalInterrupt();
    return true;
  }

  public async Task<bool> StopShowAsync(Guid showId, string reason, CancellationToken cancellationToken) {
    ActiveShowRuntime? stoppedSession = null;
    lock (_stateLock) {
      if (_activeSession?.ShowId == showId) {
        stoppedSession = _activeSession;
        _activeSession = null;
      }
    }

    if (stoppedSession is null) {
      return false;
    }

    _sessionTrackIndex.Remove(stoppedSession.SessionId);
    logger.LogInformation("Show {ShowId} stopped. Reason: {Reason}", showId, reason);
    await PublishSessionStoppedAsync(stoppedSession, reason, cancellationToken);
    SignalInterrupt();
    return true;
  }

  public async Task<bool> StopActiveShowAsync(string reason, CancellationToken cancellationToken) {
    ActiveShowRuntime? stoppedSession = null;
    lock (_stateLock) {
      if (_activeSession is not null) {
        stoppedSession = _activeSession;
        _activeSession = null;
      }
    }

    if (stoppedSession is null) {
      return false;
    }

    _sessionTrackIndex.Remove(stoppedSession.SessionId);
    logger.LogInformation("Active session {SessionId} stopped. Reason: {Reason}", stoppedSession.SessionId, reason);
    await PublishSessionStoppedAsync(stoppedSession, reason, cancellationToken);
    SignalInterrupt();
    return true;
  }

  public Task SkipCurrentTrackAsync(string reason, CancellationToken cancellationToken) {
    logger.LogInformation("Track skip requested. Reason: {Reason}", reason);
    SignalInterrupt();
    return Task.CompletedTask;
  }

  public async Task<PlayoutTrack?> SelectNextTrackAsync(CancellationToken cancellationToken) {
    var expiredSession = ExpireActiveSessionIfNeeded();
    if (expiredSession is not null) {
      await PublishSessionStoppedAsync(expiredSession, "Session duration elapsed.", cancellationToken);
    }

    var options = optionsMonitor.CurrentValue;

    ActiveShowRuntime? activeSession;
    var tracksSinceLastJingle = 0;
    var shouldPlayJingle = false;
    lock (_stateLock) {
      activeSession = _activeSession;
      tracksSinceLastJingle = _tracksSinceLastJingle;
      shouldPlayJingle = options.JingleEveryTracks > 0 && tracksSinceLastJingle >= options.JingleEveryTracks;
    }

    TrackCandidate? candidate = null;

    if (shouldPlayJingle) {
      var jingles = await mediaLibrary.GetJinglesAsync(cancellationToken);
      if (jingles.Count > 0) {
        var jinglePath = PickRandom(jingles);
        var (jingleTitle, jingleArtist) = AudioTagReader.Read(jinglePath);
        candidate = new TrackCandidate(
          TrackPath: jinglePath,
          Source: "jingle",
          SessionId: null,
          ShowId: null,
          ShowName: null,
          Title: jingleTitle,
          Artist: jingleArtist,
          ImageUrl: null);
      }
    }

    if (candidate is null && activeSession is not null) {
      var showTracks = await mediaLibrary.GetShowTracksAsync(
        new ScheduledShow { PlaylistPath = activeSession.PlaylistPath },
        cancellationToken);

      if (showTracks.Count > 0) {
        var track = SelectNextSessionTrack(activeSession.SessionId, showTracks);
        candidate = new TrackCandidate(
          TrackPath: track,
          Source: "show",
          SessionId: activeSession.SessionId,
          ShowId: activeSession.ShowId,
          ShowName: activeSession.ShowName,
          Title: null,
          Artist: activeSession.Artist,
          ImageUrl: activeSession.ImageUrl);
      } else {
        logger.LogWarning(
          "Active session {SessionId} has no playable audio in path {PlaylistPath}",
          activeSession.SessionId,
          activeSession.PlaylistPath);
      }
    }

    if (candidate is null) {
      var deadAirTracks = await mediaLibrary.GetDeadAirTracksAsync(cancellationToken);
      if (deadAirTracks.Count > 0) {
        var deadAirPath = PickRandom(deadAirTracks);
        var (deadAirTitle, deadAirArtist) = AudioTagReader.Read(deadAirPath);
        candidate = new TrackCandidate(
          TrackPath: deadAirPath,
          Source: "dead-air",
          SessionId: null,
          ShowId: null,
          ShowName: null,
          Title: deadAirTitle,
          Artist: deadAirArtist,
          ImageUrl: null);
      }
    }

    if (candidate is null) {
      lock (_stateLock) {
        if (_currentTrack is not null) {
          _currentTrack = null;
          _reportedTrack = null;
          _trackSequence++;
        }
      }

      return null;
    }

    var duration = await audioProbeService.GetDurationAsync(candidate.TrackPath, cancellationToken);
    if (duration <= TimeSpan.Zero) {
      duration = TimeSpan.FromSeconds(Math.Max(1, options.DefaultTrackDurationSeconds));
    }

    var now = DateTimeOffset.UtcNow;
    var nextTrack = new PlayoutTrack(
      FilePath: candidate.TrackPath,
      Source: candidate.Source,
      SessionId: candidate.SessionId,
      ShowId: candidate.ShowId,
      ShowName: candidate.ShowName,
      Title: ResolveTitle(candidate.TrackPath, candidate.Title, candidate.ShowName),
      Artist: candidate.Artist,
      ImageUrl: candidate.ImageUrl,
      StartedUtc: now,
      Duration: duration);

    string? previousSource;
    long sequenceAtSelection;
    lock (_stateLock) {
      previousSource = _currentTrack?.Source;
      _currentTrack = nextTrack;
      _trackSequence++;
      sequenceAtSelection = _trackSequence;
      _tracksSinceLastJingle = nextTrack.Source.Equals("jingle", StringComparison.OrdinalIgnoreCase)
        ? 0
        : _tracksSinceLastJingle + 1;
    }

    // AudioMixEngine starts crossfading into this track the moment it gets
    // it back from this call, but it isn't actually the sole thing on air
    // until the crossfade finishes — report it (webhook + GetSnapshot) only
    // once that's true, so the Now Playing display doesn't jump ahead of
    // what listeners are actually hearing by the crossfade's duration.
    var crossfadeSeconds = Math.Clamp(
      options.Audio.CrossfadeSeconds,
      0,
      GetTrackWindow(nextTrack).TotalSeconds / 2);

    _ = ReportTrackStartedAsync(nextTrack, previousSource, sequenceAtSelection, crossfadeSeconds, cancellationToken);

    return nextTrack;
  }

  private async Task ReportTrackStartedAsync(
    PlayoutTrack track,
    string? previousSource,
    long sequenceAtSelection,
    double crossfadeSeconds,
    CancellationToken cancellationToken) {
    try {
      if (crossfadeSeconds > 0) {
        await Task.Delay(TimeSpan.FromSeconds(crossfadeSeconds), cancellationToken);
      }

      lock (_stateLock) {
        if (_trackSequence != sequenceAtSelection) {
          // A newer track already superseded this one (e.g. a manual skip
          // during the crossfade) before it ever became the sole thing on
          // air — that track's own delayed report will fire instead, so
          // don't publish stale/incorrect state for this one.
          return;
        }

        _reportedTrack = track;
      }

      await eventPublisher.PublishAsync(
        "playout.track.started",
        new {
          sessionId = track.SessionId,
          showId = track.ShowId,
          source = track.Source,
          title = track.Title,
          artist = track.Artist,
          imageUrl = track.ImageUrl,
          trackPath = track.FilePath,
          startedAtUtc = track.StartedUtc,
          durationSeconds = track.Duration.TotalSeconds,
        },
        cancellationToken);

      if (track.Source.Equals("dead-air", StringComparison.OrdinalIgnoreCase) &&
          !string.Equals(previousSource, "dead-air", StringComparison.OrdinalIgnoreCase)) {
        await eventPublisher.PublishAsync(
          "playout.fallback.started",
          new {
            reason = "No scheduled audio available.",
            startedAtUtc = track.StartedUtc,
            trackPath = track.FilePath,
          },
          cancellationToken);
      }
    } catch (OperationCanceledException) {
      // Service shutting down — nothing to report.
    } catch (Exception exception) {
      logger.LogError(exception, "Failed to report track started for {TrackPath}.", track.FilePath);
    }
  }

  public TimeSpan GetTrackWindow(PlayoutTrack track) {
    if (!track.Source.Equals("show", StringComparison.OrdinalIgnoreCase)) {
      return track.Duration;
    }

    lock (_stateLock) {
      if (_activeSession is null) {
        return TimeSpan.Zero;
      }

      if (track.ShowId.HasValue) {
        if (_activeSession.ShowId != track.ShowId) {
          return TimeSpan.Zero;
        }
      } else if (_activeSession.ShowId.HasValue) {
        return TimeSpan.Zero;
      }

      var remaining = _activeSession.EndsUtc - DateTimeOffset.UtcNow;
      if (remaining <= TimeSpan.Zero) {
        return TimeSpan.Zero;
      }

      return remaining < track.Duration ? remaining : track.Duration;
    }
  }

  public async Task<bool> WaitForInterruptAsync(TimeSpan duration, CancellationToken cancellationToken) {
    if (duration <= TimeSpan.Zero) {
      return false;
    }

    while (_interruptSignal.CurrentCount > 0) {
      _interruptSignal.Wait(0);
    }

    using var timeout = new CancellationTokenSource(duration);
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

    try {
      await _interruptSignal.WaitAsync(linked.Token);
      return true;
    } catch (OperationCanceledException) when (timeout.IsCancellationRequested) {
      return false;
    }
  }

  public PlayoutSnapshot GetSnapshot() {
    lock (_stateLock) {
      return new PlayoutSnapshot(
        ActiveSessionId: _activeSession?.SessionId,
        ActiveShowId: _activeSession?.ShowId,
        ActiveShowName: _activeSession?.ShowName,
        ActiveArtist: _activeSession?.Artist,
        ActiveImageUrl: _activeSession?.ImageUrl,
        ActiveShowEndsUtc: _activeSession?.EndsUtc,
        CurrentSource: _currentTrack?.Source,
        CurrentTrackPath: _currentTrack?.FilePath,
        CurrentShowName: _currentTrack?.ShowName,
        CurrentTrackTitle: _currentTrack?.Title,
        CurrentTrackArtist: _currentTrack?.Artist,
        CurrentTrackStartedUtc: _currentTrack?.StartedUtc,
        CurrentTrackDuration: _currentTrack?.Duration,
        TracksSinceLastJingle: _tracksSinceLastJingle,
        TrackSequence: _trackSequence,
        // Lags Current* by the crossfade duration — this is what's actually
        // audible on the stream right now, not just what the engine has
        // started mixing in. Display/reporting consumers (Now Playing)
        // should read these, not Current*.
        ReportedSource: _reportedTrack?.Source,
        ReportedTrackPath: _reportedTrack?.FilePath,
        ReportedShowName: _reportedTrack?.ShowName,
        ReportedTrackTitle: _reportedTrack?.Title,
        ReportedTrackArtist: _reportedTrack?.Artist,
        ReportedTrackImageUrl: _reportedTrack?.ImageUrl,
        ReportedTrackStartedUtc: _reportedTrack?.StartedUtc,
        ReportedTrackDuration: _reportedTrack?.Duration);
    }
  }

  private void ReplaceActiveSession(ActiveShowRuntime nextSession, out ActiveShowRuntime? previousSession) {
    lock (_stateLock) {
      previousSession = _activeSession;
      if (previousSession is not null) {
        _sessionTrackIndex.Remove(previousSession.SessionId);
      }

      _activeSession = nextSession;
      if (!_sessionTrackIndex.ContainsKey(nextSession.SessionId)) {
        _sessionTrackIndex[nextSession.SessionId] = 0;
      }
    }
  }

  private string SelectNextSessionTrack(string sessionId, IReadOnlyList<string> tracks) {
    lock (_stateLock) {
      var index = _sessionTrackIndex.TryGetValue(sessionId, out var existingIndex) ? existingIndex : 0;
      var selected = tracks[index % tracks.Count];
      _sessionTrackIndex[sessionId] = (index + 1) % tracks.Count;
      return selected;
    }
  }

  private string PickRandom(IReadOnlyList<string> files) {
    lock (_random) {
      return files[_random.Next(files.Count)];
    }
  }

  private ActiveShowRuntime? ExpireActiveSessionIfNeeded() {
    ActiveShowRuntime? expiredSession = null;
    lock (_stateLock) {
      if (_activeSession is not null && _activeSession.EndsUtc <= DateTimeOffset.UtcNow) {
        expiredSession = _activeSession;
        _activeSession = null;
        _sessionTrackIndex.Remove(expiredSession.SessionId);
      }
    }

    if (expiredSession is not null) {
      logger.LogInformation(
        "Session {SessionId} ({ShowName}) expired at {EndUtc}",
        expiredSession.SessionId,
        expiredSession.ShowName,
        expiredSession.EndsUtc);
      SignalInterrupt();
    }

    return expiredSession;
  }

  private DateTimeOffset ResolveShowEnd(ScheduledShow show) {
    if (!string.IsNullOrWhiteSpace(show.CronExpression)) {
      return DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, show.DurationMinutes));
    }

    if (show.OneOffEndUtc.HasValue) {
      return show.OneOffEndUtc.Value.ToUniversalTime();
    }

    return DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, show.DurationMinutes));
  }

  private async Task PublishSessionStartedAsync(
    ActiveShowRuntime session,
    string source,
    CancellationToken cancellationToken) {
    await eventPublisher.PublishAsync(
      "playout.session.started",
      new {
        sessionId = session.SessionId,
        showId = session.ShowId,
        source,
        title = session.ShowName,
        artist = session.Artist,
        imageUrl = session.ImageUrl,
        sourcePath = session.PlaylistPath,
        startsAtUtc = DateTimeOffset.UtcNow,
        endsAtUtc = session.EndsUtc,
        metadata = session.Metadata,
      },
      cancellationToken);
  }

  private async Task PublishSessionStoppedAsync(
    ActiveShowRuntime session,
    string reason,
    CancellationToken cancellationToken) {
    await eventPublisher.PublishAsync(
      "playout.session.stopped",
      new {
        sessionId = session.SessionId,
        showId = session.ShowId,
        source = session.ShowId.HasValue ? "scheduled" : "external",
        title = session.ShowName,
        artist = session.Artist,
        imageUrl = session.ImageUrl,
        sourcePath = session.PlaylistPath,
        reason,
        stoppedAtUtc = DateTimeOffset.UtcNow,
        metadata = session.Metadata,
      },
      cancellationToken);
  }

  /// <summary>Prefers the track's own ID3 tag title (read by AudioTagReader
  /// when the candidate was built); falls back to the filename, then the
  /// show name, matching the old filename-only behavior when no tag exists.</summary>
  private static string ResolveTitle(string trackPath, string? tagTitle, string? showName) {
    if (!string.IsNullOrWhiteSpace(tagTitle)) {
      return tagTitle;
    }

    var fileName = Path.GetFileNameWithoutExtension(trackPath);
    if (!string.IsNullOrWhiteSpace(fileName)) {
      return fileName;
    }

    return string.IsNullOrWhiteSpace(showName) ? "Unknown track" : showName;
  }

  private void SignalInterrupt() {
    try {
      _interruptSignal.Release();
    } catch (SemaphoreFullException) {
      logger.LogDebug("Interrupt signal semaphore was already full.");
    }
  }

  private sealed record ActiveShowRuntime(
    Guid? ShowId,
    string SessionId,
    string ShowName,
    string PlaylistPath,
    string? Artist,
    string? ImageUrl,
    int Priority,
    DateTimeOffset EndsUtc,
    IReadOnlyDictionary<string, string>? Metadata);

  private sealed record TrackCandidate(
    string TrackPath,
    string Source,
    string? SessionId,
    Guid? ShowId,
    string? ShowName,
    string? Title,
    string? Artist,
    string? ImageUrl);
}
