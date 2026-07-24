using KACL.Common;
using KACL.Models;

namespace KACL.Api.Shows;

public static class ShowMappingExtensions {
  public static ScheduledShow ToEntity(this CreateShowRequest request, string contentRootPath) {
    var utcNow = DateTimeOffset.UtcNow;
    return new ScheduledShow {
      Id = request.Id ?? Guid.NewGuid(),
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

  // Same field set as the UpdateShowRequest overload above — used by
  // POST /shows when the caller supplies an Id that already exists (upsert).
  public static void ApplyTo(this CreateShowRequest request, ScheduledShow show, string contentRootPath) {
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

  public static ShowResponse ToResponse(this ScheduledShow show) {
    return new ShowResponse(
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
  }

  private static string? NormalizeCron(string? cronExpression) {
    return string.IsNullOrWhiteSpace(cronExpression) ? null : cronExpression.Trim();
  }
}
