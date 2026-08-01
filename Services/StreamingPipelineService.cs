using System.Diagnostics;
using KACL.Models;
using KACL.Options;
using Microsoft.Extensions.Options;
using NAudio.Lame;
using NAudio.Wave;

namespace KACL.Services;

/// <summary>
/// Encodes AudioMixEngine's continuous PCM output to MP3 in-process (via
/// NAudio.Lame — no ffmpeg, no Icecast) and publishes the encoded bytes to
/// LiveStreamBroadcaster, which fans them out to however many HTTP
/// listeners are currently connected. Paced to real time (not run flat out)
/// so a listener joining mid-stream hears "now", the same guarantee
/// Icecast/ffmpeg's `-re` flag gave before.
/// </summary>
public sealed class StreamingPipelineService(
  AudioMixEngine audioMixEngine,
  IPlayoutCoordinator playoutCoordinator,
  LiveStreamBroadcaster broadcaster,
  IOptionsMonitor<AutomationOptions> optionsMonitor,
  ILogger<StreamingPipelineService> logger) : BackgroundService, IStreamOutputService {
  private readonly object _statusLock = new();
  private bool _encoderRunning;
  private string? _activeTrackPath;
  private DateTimeOffset? _lastTrackChangeUtc;
  private string? _lastError;
  private long _observedTrackSequence = -1;

  public StreamStatusSnapshot GetStatus() {
    lock (_statusLock) {
      return new StreamStatusSnapshot(
        _encoderRunning,
        broadcaster.ListenerCount,
        _activeTrackPath,
        _lastTrackChangeUtc,
        _lastError,
        DateTimeOffset.UtcNow);
    }
  }

  protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
    // AudioMixEngine.ExecuteAsync sets _format and _outputWrapper as two
    // separate field writes on its first tick, in that order — waiting on
    // Format here (as this used to) only proves the *first* write has
    // happened, not the second, and since these are two independently
    // scheduled BackgroundServices there's a real window where Format
    // stops throwing before Output does. This crashed the whole host
    // (InvalidOperationException from an unprotected `audioMixEngine.Output`
    // read a few lines below, fatal by default via
    // HostOptions.BackgroundServiceExceptionBehavior). Wait on Output
    // itself — the field actually needed next — so there's no gap left to
    // race.
    while (true) {
      try {
        _ = audioMixEngine.Output;
        break;
      } catch (InvalidOperationException) {
        await Task.Delay(50, stoppingToken);
      }
    }

    var audioOptions = optionsMonitor.CurrentValue.Audio;
    var pcmFormat = new WaveFormat(audioOptions.SampleRateHz, 16, audioOptions.Channels);
    var output = audioMixEngine.Output;

    await using var broadcastStream = new BroadcastStream(broadcaster);
    using var encoder = new LameMP3FileWriter(broadcastStream, pcmFormat, audioOptions.Mp3BitrateKbps);

    lock (_statusLock) {
      _encoderRunning = true;
    }
    logger.LogInformation("Streaming pipeline (NAudio, in-process, no ffmpeg) started.");

    // 100ms chunks — small enough for low join latency, large enough to
    // keep syscall/encode overhead sane.
    var samplesPerChannel = audioOptions.SampleRateHz / 10;
    var floatBuffer = new float[samplesPerChannel * audioOptions.Channels];
    var pcmBytes = new byte[floatBuffer.Length * 2];
    var chunkDuration = TimeSpan.FromSeconds(0.1);

    var stopwatch = Stopwatch.StartNew();
    var chunksProcessed = 0L;

    try {
      while (!stoppingToken.IsCancellationRequested) {
        // ISampleProvider.Read is allowed to return fewer samples than
        // requested even when more audio is available right now (NLayer's
        // MP3 frame decoding and WdlResamplingSampleProvider both routinely
        // do this) — a single un-looped call here would silently encode
        // less than 100ms of audio some ticks while the pacing below still
        // advances by a full 100ms, letting real consumption drift behind
        // wall-clock time. That drift is what let AudioMixEngine's
        // wall-clock-timed transitions fire before a crossfade's
        // sample-count-based completion, nesting a second crossfade on top
        // of an unfinished one and producing audible warbling on
        // transitions. Loop until the buffer is actually full.
        // Capped, not just "until zero": a provider that keeps returning
        // small nonzero counts without ever truly hitting EOF (seen with
        // certain NAudio decoder/resampler edge cases) would otherwise spin
        // this loop forever — the encoder loop, and eventually the whole
        // process, hanging rather than a clean stop. 64 iterations is far
        // more than any well-behaved provider needs to fill one 100ms
        // buffer; hitting the cap just means this tick encodes whatever
        // was actually read instead of the full 100ms, which is the same
        // graceful degradation a true partial read already gets.
        const int maxReadAttempts = 64;
        var read = 0;
        var attempts = 0;
        while (read < floatBuffer.Length && attempts < maxReadAttempts) {
          var chunkRead = output.Read(floatBuffer, read, floatBuffer.Length - read);
          attempts++;
          if (chunkRead <= 0) {
            break;
          }
          read += chunkRead;
        }
        if (attempts >= maxReadAttempts && read < floatBuffer.Length) {
          logger.LogWarning(
            "Output.Read returned small partial reads {Attempts} times in a row without reaching EOF or filling the buffer ({Read}/{Requested} samples) — capping this tick instead of spinning.",
            attempts, read, floatBuffer.Length);
        }
        if (read > 0) {
          ConvertFloatToPcm16(floatBuffer, read, pcmBytes);
          encoder.Write(pcmBytes, 0, read * 2);
        }

        UpdateActiveTrack();

        chunksProcessed++;
        var targetElapsed = TimeSpan.FromTicks(chunkDuration.Ticks * chunksProcessed);
        var delay = targetElapsed - stopwatch.Elapsed;
        if (delay > TimeSpan.Zero) {
          await Task.Delay(delay, stoppingToken);
        }
      }
    } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
      // Normal shutdown.
    } catch (Exception exception) {
      lock (_statusLock) {
        _lastError = exception.Message;
      }
      logger.LogError(exception, "Streaming pipeline encoder loop failed.");
    } finally {
      lock (_statusLock) {
        _encoderRunning = false;
      }
      logger.LogInformation("Streaming pipeline stopped.");
    }
  }

  private void UpdateActiveTrack() {
    var snapshot = playoutCoordinator.GetSnapshot();
    if (snapshot.TrackSequence == _observedTrackSequence) {
      return;
    }

    _observedTrackSequence = snapshot.TrackSequence;
    lock (_statusLock) {
      _activeTrackPath = snapshot.CurrentTrackPath;
      _lastTrackChangeUtc = DateTimeOffset.UtcNow;
    }
  }

  private static void ConvertFloatToPcm16(float[] source, int count, byte[] destination) {
    for (var i = 0; i < count; i++) {
      var sample = Math.Clamp(source[i], -1f, 1f);
      var value = (short)(sample * short.MaxValue);
      destination[i * 2] = (byte)(value & 0xFF);
      destination[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
    }
  }

  /// <summary>Write-only Stream that publishes each encoded chunk straight
  /// to the broadcaster instead of buffering to disk/memory.</summary>
  private sealed class BroadcastStream(LiveStreamBroadcaster broadcaster) : Stream {
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position {
      get => throw new NotSupportedException();
      set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) {
      if (count <= 0) {
        return;
      }

      var chunk = new byte[count];
      Buffer.BlockCopy(buffer, offset, chunk, 0, count);
      broadcaster.Publish(chunk);
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
  }
}
