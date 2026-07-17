using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using FerglieSoap.Options;
using Microsoft.Extensions.Options;

namespace FerglieSoap.Services;

public sealed class FfprobeAudioProbeService(
    IOptionsMonitor<AutomationOptions> optionsMonitor,
    ILogger<FfprobeAudioProbeService> logger) : IAudioProbeService
{
    public async Task<TimeSpan> GetDurationAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            logger.LogWarning("Audio duration probe requested for missing file: {FilePath}", filePath);
            return DefaultDuration();
        }

        var startInfo = new ProcessStartInfo("ffprobe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-show_entries");
        startInfo.ArgumentList.Add("format=duration");
        startInfo.ArgumentList.Add("-of");
        startInfo.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
        startInfo.ArgumentList.Add(filePath);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                logger.LogError("ffprobe failed to start for file: {FilePath}", filePath);
                return DefaultDuration();
            }
        }
        catch (Win32Exception exception)
        {
            logger.LogError(exception, "ffprobe was not found while probing file: {FilePath}", filePath);
            return DefaultDuration();
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "ffprobe failed to initialize for file: {FilePath}", filePath);
            return DefaultDuration();
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(cancellationToken);

        var stdout = (await stdoutTask).Trim();
        var stderr = (await stderrTask).Trim();

        if (process.ExitCode != 0)
        {
            logger.LogWarning(
                "ffprobe exited with code {ExitCode} for {FilePath}. stderr: {Stderr}",
                process.ExitCode,
                filePath,
                stderr);
            return DefaultDuration();
        }

        if (double.TryParse(stdout, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        logger.LogWarning("Could not parse ffprobe duration output '{Output}' for file {FilePath}", stdout, filePath);
        return DefaultDuration();
    }

    private TimeSpan DefaultDuration() =>
        TimeSpan.FromSeconds(Math.Max(1, optionsMonitor.CurrentValue.DefaultTrackDurationSeconds));
}
