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
    // AudioMixEngine.ExecuteAsync sets its format on its own first tick;
    // wait for it rather than racing StartAsync ordering between the two
    // hosted services.
    while (true) {
      try {
        _ = audioMixEngine.Format;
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
        var read = output.Read(floatBuffer, 0, floatBuffer.Length);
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
