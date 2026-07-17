using System.ComponentModel;
using System.Diagnostics;
using FerglieSoap.Common;
using FerglieSoap.Models;
using FerglieSoap.Options;
using Microsoft.Extensions.Options;

namespace FerglieSoap.Services;

public sealed class StreamingPipelineService(
    IPlayoutCoordinator playoutCoordinator,
    IHostEnvironment hostEnvironment,
    IOptionsMonitor<AutomationOptions> optionsMonitor,
    ILogger<StreamingPipelineService> logger) : BackgroundService, IStreamOutputService
{
    private readonly object _processLock = new();
    private ManagedProcess? _mp3Process;
    private ManagedProcess? _aacProcess;
    private ManagedProcess? _hlsProcess;
    private long _observedTrackSequence = -1;
    private DateTimeOffset? _lastRestartUtc;
    private string? _lastError;

    public StreamStatusSnapshot GetStatus()
    {
        lock (_processLock)
        {
            return new StreamStatusSnapshot(
                _mp3Process is { Process.HasExited: false },
                _aacProcess is { Process.HasExited: false },
                _hlsProcess is { Process.HasExited: false },
                _hlsProcess?.TrackPath ?? _mp3Process?.TrackPath ?? _aacProcess?.TrackPath,
                _lastRestartUtc,
                _lastError,
                DateTimeOffset.UtcNow);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Streaming pipeline service started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var snapshot = playoutCoordinator.GetSnapshot();
            if (snapshot.TrackSequence != _observedTrackSequence)
            {
                _observedTrackSequence = snapshot.TrackSequence;
                await RestartOutputsForTrackAsync(snapshot.CurrentTrackPath, stoppingToken);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(750), stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await StopAllProcessesAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    private async Task RestartOutputsForTrackAsync(string? trackPath, CancellationToken cancellationToken)
    {
        await StopAllProcessesAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(trackPath))
        {
            return;
        }

        if (!File.Exists(trackPath))
        {
            SetLastError($"Current track '{trackPath}' is missing.");
            logger.LogWarning("Skipping stream restart because track file does not exist: {TrackPath}", trackPath);
            return;
        }

        var options = optionsMonitor.CurrentValue;
        var hlsOutputPath = PathResolver.Resolve(hostEnvironment.ContentRootPath, options.HlsOutputFolder);
        Directory.CreateDirectory(hlsOutputPath);
        CleanupHlsArtifacts(hlsOutputPath);

        try
        {
            if (options.Icecast.Enabled)
            {
                var mp3Info = BuildMp3ProcessStartInfo(trackPath, options);
                var aacInfo = BuildAacProcessStartInfo(trackPath, options);
                lock (_processLock)
                {
                    _mp3Process = StartProcess("icecast-mp3", trackPath, mp3Info);
                    _aacProcess = StartProcess("icecast-aac", trackPath, aacInfo);
                }
            }

            var hlsInfo = BuildHlsProcessStartInfo(trackPath, options, hlsOutputPath);
            lock (_processLock)
            {
                _hlsProcess = StartProcess("hls", trackPath, hlsInfo);
                _lastRestartUtc = DateTimeOffset.UtcNow;
                _lastError = null;
            }

            logger.LogInformation("Streaming outputs restarted for track {TrackPath}", trackPath);
        }
        catch (Win32Exception exception)
        {
            SetLastError($"ffmpeg executable was not found: {exception.Message}");
            logger.LogError(exception, "Failed to start ffmpeg for track {TrackPath}", trackPath);
            await StopAllProcessesAsync(cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            SetLastError($"ffmpeg process start failed: {exception.Message}");
            logger.LogError(exception, "Failed to start ffmpeg process for track {TrackPath}", trackPath);
            await StopAllProcessesAsync(cancellationToken);
        }
    }

    private async Task StopAllProcessesAsync(CancellationToken cancellationToken)
    {
        ManagedProcess? mp3;
        ManagedProcess? aac;
        ManagedProcess? hls;

        lock (_processLock)
        {
            mp3 = _mp3Process;
            aac = _aacProcess;
            hls = _hlsProcess;
            _mp3Process = null;
            _aacProcess = null;
            _hlsProcess = null;
        }

        await StopProcessAsync(mp3, cancellationToken);
        await StopProcessAsync(aac, cancellationToken);
        await StopProcessAsync(hls, cancellationToken);
    }

    private async Task StopProcessAsync(ManagedProcess? managedProcess, CancellationToken cancellationToken)
    {
        if (managedProcess is null)
        {
            return;
        }

        var process = managedProcess.Process;
        if (!process.HasExited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (InvalidOperationException)
            {
                logger.LogDebug("Process {Name} exited before stop handling completed.", managedProcess.Name);
            }
        }

        process.Dispose();
    }

    private ManagedProcess StartProcess(string name, string trackPath, ProcessStartInfo startInfo)
    {
        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.Exited += (_, _) =>
        {
            if (process.ExitCode != 0)
            {
                SetLastError($"Process {name} exited with code {process.ExitCode}");
                logger.LogWarning("Stream process {Name} exited with code {ExitCode}", name, process.ExitCode);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start stream process '{name}'.");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync()) is not null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        logger.LogDebug("ffmpeg[{Name}] {Line}", name, line);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                logger.LogDebug("Process {Name} was disposed while reading stderr.", name);
            }
            catch (InvalidOperationException)
            {
                logger.LogDebug("Error stream for process {Name} closed.", name);
            }
        });

        return new ManagedProcess(name, trackPath, process);
    }

    private static ProcessStartInfo BuildMp3ProcessStartInfo(string trackPath, AutomationOptions options)
    {
        var psi = CreateBaseFfmpegStartInfo(trackPath);
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("libmp3lame");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add($"{Math.Max(64, options.Icecast.Mp3BitrateKbps)}k");
        psi.ArgumentList.Add("-content_type");
        psi.ArgumentList.Add("audio/mpeg");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("mp3");
        psi.ArgumentList.Add(BuildIcecastSourceUrl(options.Icecast, options.Icecast.Mp3Mount));
        return psi;
    }

    private static ProcessStartInfo BuildAacProcessStartInfo(string trackPath, AutomationOptions options)
    {
        var psi = CreateBaseFfmpegStartInfo(trackPath);
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add($"{Math.Max(64, options.Icecast.AacBitrateKbps)}k");
        psi.ArgumentList.Add("-content_type");
        psi.ArgumentList.Add("audio/aac");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("adts");
        psi.ArgumentList.Add(BuildIcecastSourceUrl(options.Icecast, options.Icecast.AacMount));
        return psi;
    }

    private static ProcessStartInfo BuildHlsProcessStartInfo(
        string trackPath,
        AutomationOptions options,
        string hlsOutputPath)
    {
        var segmentPattern = Path.Combine(hlsOutputPath, "segment_%06d.ts");
        var playlistPath = Path.Combine(hlsOutputPath, "live.m3u8");

        var psi = CreateBaseFfmpegStartInfo(trackPath);
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add("aac");
        psi.ArgumentList.Add("-b:a");
        psi.ArgumentList.Add($"{Math.Max(64, options.Icecast.AacBitrateKbps)}k");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("hls");
        psi.ArgumentList.Add("-hls_time");
        psi.ArgumentList.Add("4");
        psi.ArgumentList.Add("-hls_list_size");
        psi.ArgumentList.Add("8");
        psi.ArgumentList.Add("-hls_flags");
        psi.ArgumentList.Add("delete_segments+append_list+omit_endlist");
        psi.ArgumentList.Add("-hls_segment_filename");
        psi.ArgumentList.Add(segmentPattern);
        psi.ArgumentList.Add(playlistPath);
        return psi;
    }

    private static ProcessStartInfo CreateBaseFfmpegStartInfo(string trackPath)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("warning");
        psi.ArgumentList.Add("-re");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(trackPath);
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("0:a:0");

        return psi;
    }

    private static string BuildIcecastSourceUrl(IcecastOptions options, string mount)
    {
        var normalizedMount = mount.StartsWith("/", StringComparison.Ordinal) ? mount : $"/{mount}";
        return
            $"icecast://{Uri.EscapeDataString(options.SourceUser)}:{Uri.EscapeDataString(options.SourcePassword)}@{options.Host}:{options.Port}{normalizedMount}";
    }

    private void CleanupHlsArtifacts(string hlsOutputPath)
    {
        foreach (var file in Directory.EnumerateFiles(hlsOutputPath, "*", SearchOption.TopDirectoryOnly))
        {
            var extension = Path.GetExtension(file);
            if (!extension.Equals(".ts", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Failed to delete old HLS artifact {File}", file);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogWarning(exception, "Failed to delete old HLS artifact {File}", file);
            }
        }
    }

    private void SetLastError(string error)
    {
        lock (_processLock)
        {
            _lastError = error;
        }
    }

    private sealed record ManagedProcess(string Name, string TrackPath, Process Process);
}
