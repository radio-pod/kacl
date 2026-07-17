using FerglieSoap.Common;
using FerglieSoap.Models;
using Quartz;

namespace FerglieSoap.Api;

public sealed record ApiError(string Error);

public sealed record OperationResponse(bool Success, string Message);

public sealed record StreamEndpointsResponse(
  string Mp3Url,
  string AacUrl,
  string HlsUrl,
  StreamStatusSnapshot StreamStatus);

public sealed record ShowResponse(
  Guid Id,
  string Name,
  string PlaylistPath,
  string? CronExpression,
  DateTimeOffset? OneOffStartUtc,
  DateTimeOffset? OneOffEndUtc,
  int DurationMinutes,
  string TimeZoneId,
  bool Enabled,
  int Priority,
  DateTimeOffset CreatedUtc,
  DateTimeOffset UpdatedUtc);

public sealed record CreateShowRequest {
  public string Name { get; init; } = string.Empty;

  public string PlaylistPath { get; init; } = string.Empty;

  public string? CronExpression { get; init; }

  public DateTimeOffset? OneOffStartUtc { get; init; }

  public DateTimeOffset? OneOffEndUtc { get; init; }

  public int DurationMinutes { get; init; } = 60;

  public string TimeZoneId { get; init; } = "UTC";

  public bool Enabled { get; init; } = true;

  public int Priority { get; init; }
}

public sealed record UpdateShowRequest {
  public string Name { get; init; } = string.Empty;

  public string PlaylistPath { get; init; } = string.Empty;

  public string? CronExpression { get; init; }

  public DateTimeOffset? OneOffStartUtc { get; init; }

  public DateTimeOffset? OneOffEndUtc { get; init; }

  public int DurationMinutes { get; init; } = 60;

  public string TimeZoneId { get; init; } = "UTC";

  public bool Enabled { get; init; } = true;

  public int Priority { get; init; }
}

public static class ShowApi {
  public static string? Validate(this CreateShowRequest request, string contentRootPath) =>
    ValidateCore(
      request.Name,
      request.PlaylistPath,
      request.CronExpression,
      request.OneOffStartUtc,
      request.OneOffEndUtc,
      request.DurationMinutes,
      request.TimeZoneId,
      contentRootPath);

  public static string? Validate(this UpdateShowRequest request, string contentRootPath) =>
    ValidateCore(
      request.Name,
      request.PlaylistPath,
      request.CronExpression,
      request.OneOffStartUtc,
      request.OneOffEndUtc,
      request.DurationMinutes,
      request.TimeZoneId,
      contentRootPath);

  public static ScheduledShow ToEntity(this CreateShowRequest request, string contentRootPath) {
    var utcNow = DateTimeOffset.UtcNow;
    return new ScheduledShow {
      Id = Guid.NewGuid(),
      Name = request.Name.Trim(),
      PlaylistPath = PathResolver.Resolve(contentRootPath, request.PlaylistPath),
      CronExpression = NormalizeCron(request.CronExpression),
      OneOffStartUtc = request.OneOffStartUtc?.ToUniversalTime(),
      OneOffEndUtc = request.OneOffEndUtc?.ToUniversalTime(),
      DurationMinutes = request.DurationMinutes,
      TimeZoneId = request.TimeZoneId,
      Enabled = request.Enabled,
      Priority = request.Priority,
      CreatedUtc = utcNow,
      UpdatedUtc = utcNow
    };
  }

  public static void ApplyTo(this UpdateShowRequest request, ScheduledShow show, string contentRootPath) {
    show.Name = request.Name.Trim();
    show.PlaylistPath = PathResolver.Resolve(contentRootPath, request.PlaylistPath);
    show.CronExpression = NormalizeCron(request.CronExpression);
    show.OneOffStartUtc = request.OneOffStartUtc?.ToUniversalTime();
    show.OneOffEndUtc = request.OneOffEndUtc?.ToUniversalTime();
    show.DurationMinutes = request.DurationMinutes;
    show.TimeZoneId = request.TimeZoneId;
    show.Enabled = request.Enabled;
    show.Priority = request.Priority;
    show.UpdatedUtc = DateTimeOffset.UtcNow;
  }

  public static ShowResponse ToResponse(this ScheduledShow show) =>
    new(
      show.Id,
      show.Name,
      show.PlaylistPath,
      show.CronExpression,
      show.OneOffStartUtc,
      show.OneOffEndUtc,
      show.DurationMinutes,
      show.TimeZoneId,
      show.Enabled,
      show.Priority,
      show.CreatedUtc,
      show.UpdatedUtc);

  private static string? ValidateCore(
    string name,
    string playlistPath,
    string? cronExpression,
    DateTimeOffset? oneOffStartUtc,
    DateTimeOffset? oneOffEndUtc,
    int durationMinutes,
    string timeZoneId,
    string contentRootPath) {
    if (string.IsNullOrWhiteSpace(name)) {
      return "Name is required.";
    }

    if (string.IsNullOrWhiteSpace(playlistPath)) {
      return "PlaylistPath is required.";
    }

    var resolvedPath = PathResolver.Resolve(contentRootPath, playlistPath);
    if (!File.Exists(resolvedPath) && !Directory.Exists(resolvedPath)) {
      return $"PlaylistPath '{resolvedPath}' does not exist.";
    }

    if (durationMinutes <= 0) {
      return "DurationMinutes must be greater than zero.";
    }

    if (string.IsNullOrWhiteSpace(timeZoneId)) {
      return "TimeZoneId is required.";
    }

    try {
      _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
    } catch (TimeZoneNotFoundException) {
      return $"TimeZoneId '{timeZoneId}' was not found.";
    } catch (InvalidTimeZoneException) {
      return $"TimeZoneId '{timeZoneId}' is invalid.";
    }

    if (!string.IsNullOrWhiteSpace(cronExpression)) {
      if (!CronExpression.IsValidExpression(cronExpression)) {
        return "CronExpression is not valid.";
      }

      if (oneOffStartUtc.HasValue || oneOffEndUtc.HasValue) {
        return "CronExpression cannot be combined with OneOffStartUtc/OneOffEndUtc.";
      }

      return null;
    }

    if (!oneOffStartUtc.HasValue || !oneOffEndUtc.HasValue) {
      return "OneOffStartUtc and OneOffEndUtc are required when CronExpression is not set.";
    }

    if (oneOffEndUtc <= oneOffStartUtc) {
      return "OneOffEndUtc must be later than OneOffStartUtc.";
    }

    return null;
  }

  private static string? NormalizeCron(string? cronExpression) =>
    string.IsNullOrWhiteSpace(cronExpression) ? null : cronExpression.Trim();
}
