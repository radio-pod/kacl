using KACL.Models;
using KACL.Options;
using Microsoft.Extensions.Options;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NLayer.NAudioSupport;

namespace KACL.Services;

/// <summary>
/// Owns "what's actually on air" as one continuous PCM stream — decodes
/// tracks, resamples to a common format, and crossfades between them. Drives
/// IPlayoutCoordinator the same way PlayoutWorker used to (select a track,
/// wait out its window, repeat), but starts fetching and fading in the next
/// track a few seconds before the current one ends instead of hard-cutting.
/// StreamingPipelineService pulls continuous samples from <see cref="Output"/>.
/// </summary>
public sealed class AudioMixEngine(
  IPlayoutCoordinator playoutCoordinator,
  IOptionsMonitor<AutomationOptions> optionsMonitor,
  ILogger<AudioMixEngine> logger) : BackgroundService {
  private WaveFormat _format = null!;
  private OutputWrapper _outputWrapper = null!;
  private IDisposable? _currentDecoder;

  /// <summary>Continuous mixed audio — safe to read from any single thread
  /// (StreamingPipelineService's encode loop); not available until the
  /// format is known (first tick of ExecuteAsync).</summary>
  public ISampleProvider Output => _outputWrapper ?? throw new InvalidOperationException("AudioMixEngine has not started yet.");

  public WaveFormat Format => _format ?? throw new InvalidOperationException("AudioMixEngine has not started yet.");

  protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
    var audioOptions = optionsMonitor.CurrentValue.Audio;
    _format = WaveFormat.CreateIeeeFloatWaveFormat(audioOptions.SampleRateHz, audioOptions.Channels);
    _outputWrapper = new OutputWrapper(new SilenceProvider(_format).ToSampleProvider());

    logger.LogInformation("Audio mix engine started.");

    while (!stoppingToken.IsCancellationRequested) {
      var track = await playoutCoordinator.SelectNextTrackAsync(stoppingToken);
      if (track is null) {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        continue;
      }

      var window = playoutCoordinator.GetTrackWindow(track);
      if (window <= TimeSpan.Zero) {
        await playoutCoordinator.SkipCurrentTrackAsync("Track window elapsed immediately.", stoppingToken);
        continue;
      }

      ISampleProvider provider;
      IDisposable decoder;
      try {
        (provider, decoder) = OpenTrack(track.FilePath);
      } catch (Exception exception) {
        logger.LogWarning(exception, "Failed to decode track {TrackPath} — skipping.", track.FilePath);
        continue;
      }

      var crossfadeSeconds = Math.Clamp(audioOptions.CrossfadeSeconds, 0, window.TotalSeconds / 2);
      _outputWrapper.SwapIn(provider, _currentDecoder, _format, crossfadeSeconds);
      _currentDecoder = decoder;

      var leadTime = TimeSpan.FromSeconds(crossfadeSeconds);
      var mainWindow = window > leadTime ? window - leadTime : TimeSpan.Zero;

      // Whether we get here because the window naturally elapsed or because
      // a skip/stop/replace interrupted early, the next step is the same:
      // go fetch what's next and start crossfading into it now.
      await playoutCoordinator.WaitForInterruptAsync(mainWindow, stoppingToken);
    }
  }

  private (ISampleProvider Provider, IDisposable Decoder) OpenTrack(string path) {
    var extension = Path.GetExtension(path);

    if (extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)) {
      var reader = new WaveFileReader(path);
      return (Finish(reader.ToSampleProvider()), reader);
    }

    // Everything else is assumed to be MP3 — the only other format actually
    // present in the real dead-air/jingle/show libraries this was tested
    // against. Other extensions MediaLibraryService will still hand us
    // (.aac/.m4a/.ogg/.flac) have no cross-platform NAudio decoder and will
    // throw here, which the caller logs and skips past.
    var mp3Reader = new Mp3FileReaderBase(path, wf => new Mp3FrameDecompressor(wf));
    return (Finish(mp3Reader.ToSampleProvider()), mp3Reader);

    ISampleProvider Finish(ISampleProvider decoded) {
      if (decoded.WaveFormat.SampleRate != _format.SampleRate) {
        decoded = new WdlResamplingSampleProvider(decoded, _format.SampleRate);
      }

      return MatchChannels(decoded, _format.Channels);
    }
  }

  private static ISampleProvider MatchChannels(ISampleProvider source, int targetChannels) {
    if (source.WaveFormat.Channels == targetChannels) {
      return source;
    }

    return (source.WaveFormat.Channels, targetChannels) switch {
      (1, 2) => new MonoToStereoSampleProvider(source),
      (2, 1) => new StereoToMonoSampleProvider(source),
      _ => source,
    };
  }

  /// <summary>
  /// The single object StreamingPipelineService actually holds a reference
  /// to. Reading from it transparently follows whatever's currently "on
  /// air" — a plain track, or an in-progress crossfade — and collapses +
  /// disposes a finished crossfade's outgoing decoder the moment it
  /// completes, so nothing accumulates across track changes.
  /// </summary>
  private sealed class OutputWrapper(ISampleProvider initial) : ISampleProvider {
    private readonly object _lock = new();
    private ISampleProvider _current = initial;

    public WaveFormat WaveFormat => _current.WaveFormat;

    public void SwapIn(ISampleProvider next, IDisposable? outgoingDecoder, WaveFormat format, double crossfadeSeconds) {
      lock (_lock) {
        // If a previous crossfade hasn't finished yet — a manual skip
        // landing inside the crossfade window is the main way this
        // happens, since normal track-window timing always leaves at
        // least one full crossfade's worth of gap — snap it straight to
        // its own incoming side instead of nesting a second crossfade on
        // top of an unfinished one. Nesting sums two overlapping fade
        // curves and is audible as warbling/pumping; a snap is a single
        // discontinuity at worst; fully finishing normally is silent, and
        // is what happens in the overwhelmingly common case.
        if (_current is CrossfadeSampleProvider inProgress) {
          _current = inProgress.Incoming;
          inProgress.DisposeOutgoing();
        }

        _current = crossfadeSeconds > 0
          ? new CrossfadeSampleProvider(_current, next, outgoingDecoder, format, TimeSpan.FromSeconds(crossfadeSeconds))
          : next;

        if (crossfadeSeconds <= 0) {
          outgoingDecoder?.Dispose();
        }
      }
    }

    public int Read(float[] buffer, int offset, int count) {
      lock (_lock) {
        if (_current is CrossfadeSampleProvider {IsComplete: true} finished) {
          _current = finished.Incoming;
          finished.DisposeOutgoing();
        }

        return _current.Read(buffer, offset, count);
      }
    }
  }

  /// <summary>
  /// Sums an outgoing (fading out) and incoming (fading in) provider for
  /// exactly <paramref name="duration"/> of audio actually read (not
  /// wall-clock time, so it can't drift relative to what's been encoded).
  /// <see cref="OutputWrapper"/> is responsible for swapping to
  /// <see cref="Incoming"/> and calling <see cref="DisposeOutgoing"/> once
  /// <see cref="IsComplete"/> — this class never reads past its own window.
  /// </summary>
  private sealed class CrossfadeSampleProvider : ISampleProvider {
    private readonly int _totalSamples;
    private readonly FadeInOutSampleProvider _outgoingFade;
    private readonly FadeInOutSampleProvider _incomingFade;
    private readonly IDisposable? _outgoingDecoder;
    private readonly float[] _scratch;
    private int _samplesRead;

    public CrossfadeSampleProvider(
      ISampleProvider outgoing,
      ISampleProvider incoming,
      IDisposable? outgoingDecoder,
      WaveFormat format,
      TimeSpan duration) {
      WaveFormat = format;
      _outgoingDecoder = outgoingDecoder;
      _totalSamples = (int)(duration.TotalSeconds * format.SampleRate) * format.Channels;
      _scratch = new float[8192];

      _outgoingFade = new FadeInOutSampleProvider(outgoing, initiallySilent: false);
      _outgoingFade.BeginFadeOut(duration.TotalMilliseconds);

      Incoming = incoming;
      _incomingFade = new FadeInOutSampleProvider(incoming, initiallySilent: true);
      _incomingFade.BeginFadeIn(duration.TotalMilliseconds);
    }

    public WaveFormat WaveFormat { get; }

    public bool IsComplete => _samplesRead >= _totalSamples;

    public ISampleProvider Incoming { get; }

    public void DisposeOutgoing() => _outgoingDecoder?.Dispose();

    public int Read(float[] buffer, int offset, int count) {
      var incomingRead = _incomingFade.Read(buffer, offset, count);
      if (incomingRead < count) {
        Array.Clear(buffer, offset + incomingRead, count - incomingRead);
      }

      var remaining = count;
      var bufferPos = 0;
      while (remaining > 0 && _samplesRead < _totalSamples) {
        var chunk = Math.Min(remaining, _scratch.Length);
        var outgoingRead = _outgoingFade.Read(_scratch, 0, chunk);
        for (var i = 0; i < outgoingRead; i++) {
          buffer[offset + bufferPos + i] += _scratch[i];
        }

        bufferPos += chunk;
        remaining -= chunk;
        _samplesRead += chunk;
      }

      return count;
    }
  }
}
