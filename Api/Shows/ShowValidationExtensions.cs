using KACL.Common;
using Quartz;

namespace KACL.Api.Shows;

public static class ShowValidationExtensions {
  public static string? Validate(this CreateShowRequest request, string contentRootPath) {
    return ValidateCore(
      request.Name,
      request.PlaylistPath,
      request.CronExpression,
      request.OneOffStartUtc,
      request.OneOffEndUtc,
      request.DurationMinutes,
      request.TimeZoneId,
      contentRootPath);
  }

  public static string? Validate(this UpdateShowRequest request, string contentRootPath) {
    return ValidateCore(
      request.Name,
      request.PlaylistPath,
      request.CronExpression,
      request.OneOffStartUtc,
      request.OneOffEndUtc,
      request.DurationMinutes,
      request.TimeZoneId,
      contentRootPath);
  }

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
}
